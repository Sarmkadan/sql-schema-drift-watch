using Microsoft.EntityFrameworkCore;

namespace SqlSchemaDriftWatch.Tests;

public sealed class AdoptMigrationWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "schema-drift-adopt-" + Guid.NewGuid().ToString("N"));

    private static readonly char[] LineBreaks = ['\n', '\r', '\u0085', '\u2028', '\u2029'];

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

    [Theory]
    [InlineData("Shop; class X {}")]
    [InlineData("a..b")]
    [InlineData("1abc")]
    [InlineData("class")]
    [InlineData(" ")]
    public void Write_RejectsInvalidNamespace(string ns)
    {
        using var db = ShopDatabase.Create();

        Assert.Throws<ArgumentException>(() => AdoptMigrationWriter.Write(db.Context, "AdoptNs", _dir, [], ns));

        Assert.True(!Directory.Exists(_dir) || Directory.GetFileSystemEntries(_dir).Length == 0);
    }

    [Theory]
    [InlineData("Shop.Data.Migrations")]
    [InlineData("_a.B1")]
    public void Write_AcceptsNestedNamespace(string ns)
    {
        using var db = ShopDatabase.Create();

        var result = AdoptMigrationWriter.Write(db.Context, "AdoptNested", _dir, [], ns);

        Assert.Contains($"namespace {ns}", File.ReadAllText(result.MigrationFile), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ExistingSnapshotMissingFromOutputDir_Throws()
    {
        using var db = new AdoptGuardDb(new DbContextOptionsBuilder<AdoptGuardDb>().UseSqlite("Data Source=:memory:").Options);

        var ex = Assert.Throws<InvalidOperationException>(() => AdoptMigrationWriter.Write(db, "AdoptGuard", _dir, []));

        Assert.Contains("AdoptGuardDbModelSnapshot", ex.Message, StringComparison.Ordinal);
        Assert.True(!Directory.Exists(_dir) || Directory.GetFileSystemEntries(_dir).Length == 0);
    }

    [Fact]
    public void FindBlockers_ReturnsOnlyModelSideMismatches()
    {
        var items = Enum.GetValues<DriftKind>().Select(k => new DriftItem(k, DriftSeverity.Error, "s.t", "m")).ToList();

        var blockers = AdoptMigrationWriter.FindBlockers(items);

        Assert.Equal(
            new[]
            {
                DriftKind.MissingTable,
                DriftKind.MissingColumn,
                DriftKind.ColumnTypeMismatch,
                DriftKind.NullabilityMismatch,
                DriftKind.MissingIndex,
                DriftKind.IndexDefinitionMismatch,
            },
            blockers.Select(b => b.Kind));
    }

    [Fact]
    public void FindBlockers_ExtraObjects_AreNotBlockers()
    {
        var items = new[]
        {
            new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "Orders.IX_dba", "x"),
            new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "audit_log", "x"),
            new DriftItem(DriftKind.ExtraColumn, DriftSeverity.Warning, "Orders.Note2", "x"),
            new DriftItem(DriftKind.DefaultValueMismatch, DriftSeverity.Warning, "Customers.IsActive", "x"),
            new DriftItem(DriftKind.PendingModelChanges, DriftSeverity.Warning, "ShopDbModelSnapshot", "x"),
        };

        Assert.Empty(AdoptMigrationWriter.FindBlockers(items));
    }

    [Fact]
    public async Task FindBlockers_FromRealCheck()
    {
        using var db = ShopDatabase.Create();
        db.Execute("DROP INDEX \"IX_Customers_Email\"");

        var result = await DriftCheck.RunAsync(db.Context);

        var blocker = Assert.Single(AdoptMigrationWriter.FindBlockers(result.Items));
        Assert.Equal(DriftKind.MissingIndex, blocker.Kind);
    }

    [Theory]
    [InlineData("../Evil")]
    [InlineData("..\\Evil")]
    [InlineData("Has Space")]
    [InlineData("1Bad")]
    [InlineData("Fix-Index")]
    [InlineData("a/b")]
    public void Write_InvalidNames_ThrowAndWriteNothing(string name)
    {
        using var db = ShopDatabase.Create();

        Assert.Throws<InvalidOperationException>(() => AdoptMigrationWriter.Write(db.Context, name, _dir, []));

        Assert.True(!Directory.Exists(_dir) || Directory.GetFileSystemEntries(_dir).Length == 0);
        var parent = Path.GetDirectoryName(_dir)!;
        Assert.Empty(Directory.GetFiles(parent, "Evil*"));
    }

    [Fact]
    public void Write_NameEqualsContextClass_Throws()
    {
        using var db = ShopDatabase.Create();

        var ex = Assert.Throws<InvalidOperationException>(() => AdoptMigrationWriter.Write(db.Context, "ShopDb", _dir, []));

        Assert.Equal("The migration name cannot be the same as the DbContext class name.", ex.Message);
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public void Write_UnicodeIdentifier_IsAccepted()
    {
        using var db = ShopDatabase.Create();

        var result = AdoptMigrationWriter.Write(db.Context, "AdoptIndexÄ", _dir, []);

        Assert.True(File.Exists(result.MigrationFile));
        Assert.True(File.Exists(result.MetadataFile));
        Assert.True(File.Exists(result.SnapshotFile));
        Assert.Equal(3, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void Write_LeavesNoTempFiles()
    {
        using var db = ShopDatabase.Create();

        AdoptMigrationWriter.Write(db.Context, "AdoptClean", _dir, []);

        var files = Directory.GetFiles(_dir);
        Assert.Equal(3, files.Length);
        Assert.DoesNotContain(files, f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void Write_HeaderNeutralizesLineBreaksFromDatabaseNames()
    {
        using var db = ShopDatabase.Create();
        var adopted = new[]
        {
            new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "Orders.IX\nSystem.IO.File.Delete(\"x\");", "m", Actual: "(a)\r\n#error injected"),
            new DriftItem(DriftKind.ExtraColumn, DriftSeverity.Warning, "Orders. \u0085Note", "m", Actual: "'a'\u2028b\u2029c"),
        };

        var result = AdoptMigrationWriter.Write(db.Context, "AdoptNeutral", _dir, adopted);

        var migration = File.ReadAllText(result.MigrationFile);
        var headerLines = migration
            .Split(LineBreaks)
            .TakeWhile(line => !line.StartsWith("using ", StringComparison.Ordinal))
            .Where(line => line.Length > 0)
            .ToList();
        Assert.NotEmpty(headerLines);
        Assert.All(headerLines, line => Assert.StartsWith("//", line, StringComparison.Ordinal));
        Assert.Contains(headerLines, line => line.Contains("System.IO.File.Delete", StringComparison.Ordinal));
    }

    [Fact]
    public void Write_HeaderTruncatesLongValues()
    {
        using var db = ShopDatabase.Create();
        var adopted = new[] { new DriftItem(DriftKind.DefaultValueMismatch, DriftSeverity.Warning, "Customers.IsActive", "m", Actual: new string('x', 5000)) };

        var result = AdoptMigrationWriter.Write(db.Context, "AdoptLong", _dir, adopted);

        var line = File.ReadAllLines(result.MigrationFile).Single(l => l.StartsWith("//   DefaultValueMismatch", StringComparison.Ordinal));
        Assert.True(line.Length < 450, $"header line is {line.Length} characters");
        Assert.EndsWith("...", line, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
