using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SqlSchemaDriftWatch;

/// <summary>
/// The outcome of a drift check: items left after ignore rules, and the items the rules suppressed.
/// </summary>
public sealed record DriftCheckResult(SqlDialect Dialect, IReadOnlyList<DriftItem> Items, IReadOnlyList<DriftItem> Ignored)
{
    public int ExitCode(FailOn failOn) => DriftOutcome.ExitCode(Items, failOn);
}

/// <summary>
/// Runs a full check: model schema vs. live schema, plus a snapshot check, filtered through ignore rules.
/// </summary>
public static class DriftCheck
{
    public static async Task<DriftCheckResult> RunAsync(
        DbContext context,
        IgnoreRules? ignoreRules = null,
        DbConnection? connection = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var expected = ModelSchemaReader.Read(context);
        cancellationToken.ThrowIfCancellationRequested();

        var reader = DatabaseSchemaReaders.For(expected.Dialect);
        var conn = connection ?? context.Database.GetDbConnection();
        // Only a connection this run opened is closed again; a connection the caller already had open is left as it was.
        var wasClosed = conn.State == ConnectionState.Closed;
        try
        {
            var actual = await reader.ReadAsync(conn, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var items = new List<DriftItem>(CreateComparer(context).Compare(expected, actual));
            items.AddRange(CheckSnapshot(context));
            cancellationToken.ThrowIfCancellationRequested();

            var (reported, ignored) = (ignoreRules ?? IgnoreRules.Empty).Apply(items);
            return new DriftCheckResult(expected.Dialect, reported, ignored);
        }
        finally
        {
            if (wasClosed && conn.State != ConnectionState.Closed)
            {
                await conn.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Creates a comparer that also treats the context's configured migrations history table as infrastructure.
    /// </summary>
    private static SchemaComparer CreateComparer(DbContext context)
    {
        var comparer = new SchemaComparer();
        var historyTable = RelationalOptionsExtension.Extract(context.GetService<IDbContextOptions>()).MigrationsHistoryTableName;
        if (!string.IsNullOrEmpty(historyTable))
        {
            comparer.InfrastructureTables.Add(historyTable);
        }

        return comparer;
    }

    /// <summary>
    /// Reports a warning when the context has a migrations snapshot that no longer matches the model,
    /// meaning the next <c>migrations add</c> would emit operations the live database may already contain.
    /// </summary>
    public static IEnumerable<DriftItem> CheckSnapshot(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot;
        if (snapshot is null)
        {
            yield break;
        }

        if (context.Database.HasPendingModelChanges())
        {
            yield return new DriftItem(DriftKind.PendingModelChanges, DriftSeverity.Warning, snapshot.GetType().Name,
                $"The model differs from {snapshot.GetType().Name}; add a migration (or run 'schema-drift adopt') before deploying.");
        }
    }
}
