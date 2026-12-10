namespace SqlSchemaDriftWatch.Tests;

public sealed class AdoptMigrationWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "schema-drift-adopt-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Write_ProducesEmptyMigrationAndSnapshotOfCurrentModel()
    {
        using var db = ShopDatabase.Create();
        var adopted = new[] { new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "Orders.IX_dba_Orders_Total", "x", Actual: "(Total)") };

        var result = AdoptMigrationWriter.Write(db.Context, "AdoptDbaIndexes", _dir, adopted);

        var migration = File.ReadAllText(result.MigrationFile);
        Assert.Contains("ExtraIndex Orders.IX_dba_Orders_Total = (Total)", migration, StringComparison.Ordinal);
        Assert.Contains("class AdoptDbaIndexes", migration, StringComparison.Ordinal);
        Assert.Contains("protected override void Up(MigrationBuilder migrationBuilder)", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateTable", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateIndex", migration, StringComparison.Ordinal);

        var snapshot = File.ReadAllText(result.SnapshotFile);
        Assert.EndsWith("ShopDbModelSnapshot.cs", result.SnapshotFile, StringComparison.Ordinal);
        Assert.Contains("HasIndex(\"Email\")", snapshot, StringComparison.Ordinal);
        Assert.Contains("SqlSchemaDriftWatch.Tests.Customer", snapshot, StringComparison.Ordinal);

        var metadata = File.ReadAllText(result.MetadataFile);
        Assert.Contains($"[Migration(\"{result.MigrationId}\")]", metadata, StringComparison.Ordinal);
        Assert.EndsWith("_AdoptDbaIndexes", result.MigrationId, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_UsesExplicitNamespace()
    {
        using var db = ShopDatabase.Create();

        var result = AdoptMigrationWriter.Write(db.Context, "Adopt", _dir, [], "Shop.Data.Migrations");

        Assert.Contains("namespace Shop.Data.Migrations", File.ReadAllText(result.MigrationFile), StringComparison.Ordinal);
        Assert.Contains("no drift items", File.ReadAllText(result.MigrationFile), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
