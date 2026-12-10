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

        using var services = BuildDesignTimeServices(context);
        var generator = services.GetRequiredService<IMigrationsCodeGeneratorSelector>().Select("C#");
        var idGenerator = services.GetRequiredService<IMigrationsIdGenerator>();
        var model = context.GetService<IDesignTimeModel>().Model;
        var contextType = context.GetType();

        var existingSnapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot?.GetType();
        var ns = migrationNamespace ?? existingSnapshot?.Namespace ?? $"{contextType.Namespace}.Migrations".TrimStart('.');
        var snapshotName = existingSnapshot?.Name ?? $"{contextType.Name}ModelSnapshot";
        var snapshotNamespace = existingSnapshot?.Namespace ?? ns;
        var migrationId = idGenerator.GenerateId(migrationName);

        var migrationCode = generator.GenerateMigration(ns, migrationName, Array.Empty<MigrationOperation>(), Array.Empty<MigrationOperation>());
        var metadataCode = generator.GenerateMetadata(ns, contextType, migrationName, migrationId, model);
        var snapshotCode = generator.GenerateSnapshot(snapshotNamespace, contextType, snapshotName, model);

        Directory.CreateDirectory(outputDirectory);
        var extension = generator.FileExtension;
        var migrationFile = Path.Combine(outputDirectory, migrationId + extension);
        var metadataFile = Path.Combine(outputDirectory, migrationId + ".Designer" + extension);
        var snapshotFile = Path.Combine(outputDirectory, snapshotName + extension);

        File.WriteAllText(migrationFile, Header(adopted) + migrationCode);
        File.WriteAllText(metadataFile, metadataCode);
        File.WriteAllText(snapshotFile, snapshotCode);
        return new AdoptResult(migrationId, migrationFile, metadataFile, snapshotFile);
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
            sb.Append("//   ").Append(item.Kind).Append(' ').Append(item.ObjectPath);
            if (item.Actual is not null)
            {
                sb.Append(" = ").Append(item.Actual);
            }

            sb.AppendLine();
        }

        sb.AppendLine();
        return sb.ToString();
    }
}
