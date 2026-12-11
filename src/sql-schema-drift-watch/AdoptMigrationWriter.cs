using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Files written by <see cref="AdoptMigrationWriter"/>.
/// </summary>
public sealed record AdoptResult(string MigrationId, string MigrationFile, string MetadataFile, string SnapshotFile);

/// <summary>
/// Writes an empty migration whose snapshot captures the current model. Use it after mapping a hotfix
/// (for example a DBA's index) in the model: the database already has the change, so <c>Up</c> stays empty,
/// but the snapshot now records it and the next real migration will not try to create it again.
/// </summary>
public static class AdoptMigrationWriter
{
    private static readonly HashSet<DriftKind> _blockerKinds = new()
    {
        DriftKind.MissingTable,
        DriftKind.MissingColumn,
        DriftKind.MissingIndex,
        DriftKind.ColumnTypeMismatch,
        DriftKind.NullabilityMismatch,
        DriftKind.IndexDefinitionMismatch,
    };

    // C# reserved keywords. A namespace segment equal to one of these does not compile.
    private static readonly HashSet<string> _csharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>
    /// Returns the items where the database lacks or differs from a model object, in input order. Such items
    /// block adoption: an empty <c>Up</c> would record the model as applied while the database does not have it.
    /// Extra database objects and default-value differences are not blockers.
    /// </summary>
    public static IReadOnlyList<DriftItem> FindBlockers(IEnumerable<DriftItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Where(i => _blockerKinds.Contains(i.Kind)).ToList();
    }

    public static AdoptResult Write(DbContext context, string migrationName, string outputDirectory, IReadOnlyList<DriftItem> adopted, string? migrationNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(adopted);
        ValidateMigrationName(context, migrationName);
        if (migrationNamespace is not null)
        {
            ValidateNamespace(migrationNamespace);
        }

        using var services = BuildDesignTimeServices(context);
        var generator = services.GetRequiredService<IMigrationsCodeGeneratorSelector>().Select("C#");
        var idGenerator = services.GetRequiredService<IMigrationsIdGenerator>();
        var model = context.GetService<IDesignTimeModel>().Model;
        var contextType = context.GetType();

        var existingSnapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot?.GetType();
        var ns = migrationNamespace ?? existingSnapshot?.Namespace ?? $"{contextType.Namespace}.Migrations".TrimStart('.');
        var snapshotName = existingSnapshot?.Name ?? $"{contextType.Name}ModelSnapshot";
        var snapshotNamespace = existingSnapshot?.Namespace ?? ns;
        if (existingSnapshot is not null)
        {
            // Without this, the snapshot would be written next to the wrong folder as a duplicate type,
            // while the real snapshot stays stale.
            var expectedPath = Path.Combine(outputDirectory, snapshotName + generator.FileExtension);
            if (!File.Exists(expectedPath))
            {
                throw new InvalidOperationException($"The model snapshot {snapshotName} exists in the application but {expectedPath} was not found; pass the project's Migrations folder as --output-dir.");
            }
        }

        var migrationId = idGenerator.GenerateId(migrationName);

        var migrationCode = generator.GenerateMigration(ns, migrationName, Array.Empty<MigrationOperation>(), Array.Empty<MigrationOperation>());
        var metadataCode = generator.GenerateMetadata(ns, contextType, migrationName, migrationId, model);
        var snapshotCode = generator.GenerateSnapshot(snapshotNamespace, contextType, snapshotName, model);

        var extension = generator.FileExtension;
        var migrationFile = Path.Combine(outputDirectory, migrationId + extension);
        var metadataFile = Path.Combine(outputDirectory, migrationId + ".Designer" + extension);
        var snapshotFile = Path.Combine(outputDirectory, snapshotName + extension);
        var targets = new[] { migrationFile, metadataFile, snapshotFile };
        EnsureInsideDirectory(outputDirectory, targets);

        var contents = new[] { Header(adopted) + migrationCode, metadataCode, snapshotCode };
        Directory.CreateDirectory(outputDirectory);
        WriteAll(targets, contents);
        return new AdoptResult(migrationId, migrationFile, metadataFile, snapshotFile);
    }

    private static void ValidateMigrationName(DbContext context, string migrationName)
    {
        if (!IsCSharpIdentifier(migrationName))
        {
            throw new InvalidOperationException($"Migration name '{migrationName}' is not a valid C# identifier.");
        }

        if (context.GetService<IMigrationsAssembly>().FindMigrationId(migrationName) is not null)
        {
            throw new InvalidOperationException($"The name '{migrationName}' is used by an existing migration.");
        }

        if (string.Equals(migrationName, context.GetType().Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The migration name cannot be the same as the DbContext class name.");
        }
    }

    private static void ValidateNamespace(string migrationNamespace)
    {
        foreach (var segment in migrationNamespace.Split('.'))
        {
            if (segment.Length == 0 || !IsCSharpIdentifier(segment) || _csharpKeywords.Contains(segment))
            {
                throw new ArgumentException(
                    $"'{migrationNamespace}' is not a valid namespace: each dot-separated segment must be a C# identifier that is not a keyword.",
                    nameof(migrationNamespace));
            }
        }
    }

    private static bool IsCSharpIdentifier(string name)
    {
        if (!(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static void EnsureInsideDirectory(string outputDirectory, IEnumerable<string> targets)
    {
        var root = Path.GetFullPath(outputDirectory);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        foreach (var target in targets)
        {
            if (!Path.GetFullPath(target).StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Refusing to write '{target}' outside the output directory.");
            }
        }
    }

    // Each file is first written to a temp name, then moved into place, so a failure while writing
    // leaves no partial migration behind. Temp files are removed if anything fails.
    private static void WriteAll(string[] targets, string[] contents)
    {
        var temps = targets.Select(t => t + ".tmp").ToList();
        try
        {
            for (var i = 0; i < targets.Length; i++)
            {
                File.WriteAllText(temps[i], contents[i]);
            }

            for (var i = 0; i < targets.Length; i++)
            {
                File.Move(temps[i], targets[i], overwrite: true);
            }
        }
        catch
        {
            foreach (var temp in temps)
            {
                File.Delete(temp);
            }

            throw;
        }
    }

    private static ServiceProvider BuildDesignTimeServices(DbContext context)
    {
        var services = new ServiceCollection();
        services.AddEntityFrameworkDesignTimeServices();
        services.AddDbContextDesignTimeServices(context);

        var providerName = context.Database.ProviderName
            ?? throw new InvalidOperationException("The DbContext has no configured database provider.");
        var providerAssembly = Assembly.Load(new AssemblyName(providerName));
        var attribute = providerAssembly.GetCustomAttribute<DesignTimeProviderServicesAttribute>();
        if (attribute is not null)
        {
            var type = providerAssembly.GetType(attribute.TypeName, throwOnError: true)!;
            var designTime = (IDesignTimeServices)Activator.CreateInstance(type)!;
            designTime.ConfigureDesignTimeServices(services);
        }

        return services.BuildServiceProvider();
    }

    private const int HeaderValueMaxLength = 200;

    private static string Header(IReadOnlyList<DriftItem> adopted)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// Adopted schema drift: the database already contains these changes, so Up/Down are intentionally empty.");
        if (adopted.Count == 0)
        {
            sb.AppendLine("//   (no drift items were reported at adoption time)");
        }

        foreach (var item in adopted)
        {
            sb.Append("//   ").Append(item.Kind).Append(' ').Append(Sanitize(item.ObjectPath));
            if (item.Actual is not null)
            {
                sb.Append(" = ").Append(Sanitize(item.Actual));
            }

            sb.AppendLine();
        }

        sb.AppendLine();
        return sb.ToString();
    }

    // Names and default expressions come from the live database and may contain line terminators, which would
    // end the // comment and turn the rest into C# source. Control characters and U+2028/U+2029 become spaces,
    // runs of spaces collapse to one, and long values are cut to HeaderValueMaxLength characters plus "...".
    private static string Sanitize(string value)
    {
        var sb = new StringBuilder(value.Length);
        var previousWasSpace = false;
        foreach (var c in value)
        {
            var replaced = (char.IsControl(c) || c is '\u2028' or '\u2029') ? ' ' : c;
            if (replaced == ' ')
            {
                if (previousWasSpace)
                {
                    continue;
                }

                previousWasSpace = true;
            }
            else
            {
                previousWasSpace = false;
            }

            sb.Append(replaced);
        }

        var text = sb.ToString();
        return text.Length <= HeaderValueMaxLength ? text : text[..HeaderValueMaxLength] + "...";
    }
}
