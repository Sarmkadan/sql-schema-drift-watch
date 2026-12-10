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
    public static DbContext Create(string assemblyPath, string contextName, string? startupAssemblyPath, string? connectionString)
    {
        var assembly = Load(assemblyPath);
        var startup = startupAssemblyPath is null ? assembly : Load(startupAssemblyPath);
        var contextType = FindContextType(assembly, contextName);

        var context = (DbContext)DbContextActivator.CreateInstance(contextType, startup, reportHandler: null, args: []);
        if (connectionString is not null)
        {
            context.Database.SetConnectionString(connectionString);
        }

        return context;
    }

    public static Type FindContextType(Assembly assembly, string contextName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
        }

        var candidates = types
            .Where(t => t is { IsAbstract: false } && typeof(DbContext).IsAssignableFrom(t))
            .Select(t => t!)
            .ToList();

        var match = candidates.FirstOrDefault(t => string.Equals(t.FullName, contextName, StringComparison.Ordinal))
            ?? candidates.SingleOrDefault(t => string.Equals(t.Name, contextName, StringComparison.Ordinal));
        if (match is not null)
        {
            return match;
        }

        var available = candidates.Count == 0 ? "none" : string.Join(", ", candidates.Select(t => t.FullName));
        throw new InvalidOperationException($"DbContext '{contextName}' not found in {assembly.GetName().Name}. Available: {available}.");
    }

    private static Assembly Load(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Assembly not found: {fullPath}", fullPath);
        }

        var resolver = new AssemblyDependencyResolver(fullPath);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var resolved = resolver.ResolveAssemblyToPath(name);
            return resolved is null ? null : context.LoadFromAssemblyPath(resolved);
        };
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
    }
}
