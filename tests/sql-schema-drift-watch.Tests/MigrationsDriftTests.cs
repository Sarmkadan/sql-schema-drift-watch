using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace SqlSchemaDriftWatch.Tests;

public sealed class MigrationsDriftTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "schema-drift-migrations-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Migrate_RunAsync_ReportsNothingAndHistoryTableIsNotFlagged()
    {
        using var connection = OpenMemoryConnection();
        using var context = CreateContext(connection, mapTitleIndex: false);
        context.Database.Migrate();

        var result = await DriftCheck.RunAsync(context);

        Assert.Empty(result.Items);
        Assert.Equal(["20261211000000_InitialCreate", "20261211000100_AddPriorityAndIndex"], context.Database.GetAppliedMigrations());
    }

    [Fact]
    public void CheckSnapshot_ModelChangedWithoutMigration_ReportsOnePendingModelChange()
    {
        using var connection = OpenMemoryConnection();
        using (var migrated = CreateContext(connection, mapTitleIndex: false))
        {
            migrated.Database.Migrate();
        }

        using var changed = CreateContext(connection, mapTitleIndex: true);

        var item = Assert.Single(DriftCheck.CheckSnapshot(changed));
        Assert.Equal(DriftKind.PendingModelChanges, item.Kind);
    }

    [Fact]
    public void Adopt_ManualIndex_IsCapturedInGeneratedSnapshot()
    {
        using var connection = OpenMemoryConnection();
        using (var migrated = CreateContext(connection, mapTitleIndex: false))
        {
            migrated.Database.Migrate();
        }

        Execute(connection, "CREATE INDEX \"IX_Tickets_Title\" ON \"Tickets\" (\"Title\")");
        Directory.CreateDirectory(_dir);
        // AdoptMigrationWriter requires the application's snapshot file to be present in the output folder.
        File.WriteAllText(Path.Combine(_dir, "MigrationDbModelSnapshot.cs"), "// placeholder");

        using var context = CreateContext(connection, mapTitleIndex: true);
        var adopted = new[] { new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "Tickets.IX_Tickets_Title", "manual index", Actual: "(Title)") };

        var result = AdoptMigrationWriter.Write(context, "AdoptManualTitleIndex", _dir, adopted);

        var snapshot = File.ReadAllText(result.SnapshotFile);
        Assert.Contains("b.HasIndex(\"Title\");", snapshot, StringComparison.Ordinal);
        Assert.Contains("b.HasIndex(\"Priority\");", snapshot, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static SqliteConnection OpenMemoryConnection()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        return connection;
    }

    private static MigrationDb CreateContext(SqliteConnection connection, bool mapTitleIndex)
    {
        var options = new DbContextOptionsBuilder<MigrationDb>()
            .UseSqlite(connection)
            .ReplaceService<IModelCacheKeyFactory, MigrationDbModelCacheKeyFactory>()
            .Options;
        return new MigrationDb(options, mapTitleIndex);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
