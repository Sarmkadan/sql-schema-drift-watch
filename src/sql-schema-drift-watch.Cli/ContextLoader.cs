using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SqlSchemaDriftWatch.Cli;

/// <summary>
/// Loads the application assembly and creates its DbContext the same way <c>dotnet ef</c> does
/// (design-time factory, application host, or parameterless constructor).
/// </summary>
public static class ContextLoader
{
    private const string EntityFrameworkCoreAssembly = "Microsoft.EntityFrameworkCore";
    private const string ConnectionEnvironmentVariable = "SCHEMA_DRIFT_CONNECTION";

    public static DbContext Create(string assemblyPath, string contextName, string? startupAssemblyPath, string? connectionString)
    {
        var mainPath = RequireFullPath(assemblyPath);
        var startupPath = startupAssemblyPath is null ? null : RequireFullPath(startupAssemblyPath);

        var loadContext = new AppLoadContext(mainPath, startupPath);
        var assembly = loadContext.LoadFromAssemblyPath(mainPath);
        var startup = startupPath is null || startupPath == mainPath ? assembly : loadContext.LoadFromAssemblyPath(startupPath);
        CheckEntityFrameworkVersion(loadContext);

        var contextType = FindContextType(assembly, contextName);

        DbContext context;
        try
        {
            context = (DbContext)DbContextActivator.CreateInstance(contextType, startup, reportHandler: null, args: []);
        }
        catch (OperationException ex)
        {
            throw CannotCreateContext(contextType, ex.Message, ex);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw CannotCreateContext(contextType, ex.InnerException.Message, ex);
        }

        var resolvedConnectionString = ResolveConnectionString(connectionString, Environment.GetEnvironmentVariable);
        if (resolvedConnectionString is not null)
        {
            context.Database.SetConnectionString(resolvedConnectionString);
        }

        return context;
    }

    /// <summary>
    /// Picks the connection string for the live database: the explicit value when it is not blank, otherwise the
    /// <c>SCHEMA_DRIFT_CONNECTION</c> environment variable when it is not blank, otherwise null (the context's own
    /// connection string is kept). Blank means null, empty, or whitespace only; the value is returned unmodified.
    /// </summary>
    public static string? ResolveConnectionString(string? explicitValue, Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        if (!string.IsNullOrWhiteSpace(explicitValue))
        {
            return explicitValue;
        }

        var fromEnvironment = getEnvironmentVariable(ConnectionEnvironmentVariable);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment;
    }

    private static InvalidOperationException CannotCreateContext(Type contextType, string reason, Exception inner) =>
        new($"Could not create DbContext '{contextType.FullName}': {reason} Add an IDesignTimeDbContextFactory<{contextType.Name}> to the application or pass --startup-assembly.", inner);

    public static Type FindContextType(Assembly assembly, string contextName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        Type?[] types;
        ReflectionTypeLoadException? loadFailure = null;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
            loadFailure = ex;
        }

        var candidates = types
            .Where(t => t is { IsAbstract: false } && typeof(DbContext).IsAssignableFrom(t))
            .Select(t => t!)
            .ToList();

        var match = MatchContextType(candidates, contextName, assembly);
        if (match is not null)
        {
            return match;
        }

        // A partially loaded assembly can hide the context; report the loader failures instead of a misleading "not found".
        if (loadFailure is not null)
        {
            throw loadFailure;
        }

        var available = candidates.Count == 0
            ? "none"
            : string.Join(", ", candidates.Select(t => t.FullName).OrderBy(n => n, StringComparer.Ordinal));
        throw new InvalidOperationException($"DbContext '{contextName}' not found in {assembly.GetName().Name}. Available: {available}.");
    }

    /// <summary>
    /// Tries the name forms in order (full name, short name, full name with nested '+' written as '.'), first exact-case
    /// and then case-insensitive. The first step with any match decides; more than one match in that step is an error.
    /// Returns null when no candidate matches at all.
    /// </summary>
    private static Type? MatchContextType(IReadOnlyList<Type> candidates, string contextName, Assembly assembly)
    {
        Func<Type, string?>[] nameForms =
        [
            t => t.FullName,
            t => t.Name,
            t => t.FullName?.Replace('+', '.'),
        ];

        foreach (var comparison in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
        {
            foreach (var nameForm in nameForms)
            {
                var matches = candidates.Where(t => string.Equals(nameForm(t), contextName, comparison)).ToList();
                if (matches.Count == 1)
                {
                    return matches[0];
                }

                if (matches.Count > 1)
                {
                    var fullNames = string.Join(", ", matches.Select(t => t.FullName).OrderBy(n => n, StringComparer.Ordinal));
                    throw new InvalidOperationException(
                        $"DbContext name '{contextName}' is ambiguous in {assembly.GetName().Name}. Use the full name: {fullNames}.");
                }
            }
        }

        return null;
    }

    private static string RequireFullPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Assembly not found: {fullPath}", fullPath);
        }

        return fullPath;
    }

    /// <summary>
    /// EF Core types must be one copy per process, so the tool's copy is shared with the app. A different major
    /// version cannot work with that copy and is rejected; a different patch is allowed with a warning.
    /// </summary>
    private static void CheckEntityFrameworkVersion(AppLoadContext loadContext)
    {
        var appPath = loadContext.ResolveAssemblyPath(EntityFrameworkCoreAssembly);
        if (appPath is null)
        {
            return;
        }

        var toolPath = typeof(DbContext).Assembly.Location;
        var appVersionText = ProductVersion(appPath);
        var toolVersionText = ProductVersion(toolPath);
        if (!Version.TryParse(appVersionText, out var appVersion) || !Version.TryParse(toolVersionText, out var toolVersion))
        {
            return;
        }

        if (appVersion.Major != toolVersion.Major)
        {
            throw new InvalidOperationException(
                $"EF Core major version mismatch: the app uses EF Core {appVersionText} but schema-drift runs with EF Core {toolVersionText}. " +
                $"Use a schema-drift build for EF Core {appVersion.Major}.x.");
        }

        if (appVersion != toolVersion)
        {
            Console.Error.WriteLine($"schema-drift: warning: the app uses EF Core {appVersionText}, schema-drift runs with {toolVersionText}; the tool's copy is used.");
        }
    }

    private static string ProductVersion(string path)
    {
        var informational = FileVersionInfo.GetVersionInfo(path).ProductVersion ?? string.Empty;
        return informational.Split('+')[0];
    }

    /// <summary>
    /// Loads the app and its dependencies from their <c>.deps.json</c> files. Assemblies the tool already ships (EF Core and
    /// the packages it depends on) are shared with the tool, so that types such as <see cref="DbContext"/> or
    /// <c>IServiceCollection</c> are the same on both sides of the boundary.
    /// </summary>
    private sealed class AppLoadContext : AssemblyLoadContext
    {
        private readonly List<AssemblyDependencyResolver> _resolvers;

        public AppLoadContext(string mainPath, string? startupPath)
            : base(name: "schema-drift-app", isCollectible: false)
        {
            _resolvers = [new AssemblyDependencyResolver(mainPath)];
            if (startupPath is not null && startupPath != mainPath)
            {
                _resolvers.Add(new AssemblyDependencyResolver(startupPath));
            }
        }

        public string? ResolveAssemblyPath(string simpleName)
        {
            var name = new AssemblyName(simpleName);
            return _resolvers.Select(r => r.ResolveAssemblyToPath(name)).FirstOrDefault(p => p is not null);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (LoadFromTool(assemblyName) is { } shared)
            {
                return shared;
            }

            var path = _resolvers.Select(r => r.ResolveAssemblyToPath(assemblyName)).FirstOrDefault(p => p is not null);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolvers.Select(r => r.ResolveUnmanagedDllToPath(unmanagedDllName)).FirstOrDefault(p => p is not null);
            return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
        }

        /// <summary>Returns the tool's copy of an assembly, or null when the tool does not ship it.</summary>
        private static Assembly? LoadFromTool(AssemblyName assemblyName)
        {
            var loaded = AssemblyLoadContext.Default.Assemblies
                .FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.Ordinal));
            if (loaded is not null)
            {
                return loaded;
            }

            try
            {
                return AssemblyLoadContext.Default.LoadFromAssemblyName(assemblyName);
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException)
            {
                return null;
            }
        }
    }
}
