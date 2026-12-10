namespace SqlSchemaDriftWatch.Tests;

public class SqliteDriftTests
{
    private static async Task<DriftCheckResult> CheckAsync(ShopDatabase db, IgnoreRules? rules = null) =>
        await DriftCheck.RunAsync(db.Context, rules);

    [Fact]
    public async Task Check_FreshDatabase_ReportsNoDrift()
    {
        using var db = ShopDatabase.Create();

        var result = await CheckAsync(db);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.ExitCode(FailOn.Info));
    }

    [Fact]
    public async Task Check_ManualIndex_ReportsExtraIndexWarning()
    {
        using var db = ShopDatabase.Create();
        db.Execute("CREATE INDEX IX_dba_Orders_Total ON Orders (Total);");

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.ExtraIndex, item.Kind);
        Assert.Equal(DriftSeverity.Warning, item.Severity);
        Assert.Equal("Orders.IX_dba_Orders_Total", item.ObjectPath);
        Assert.Equal(0, result.ExitCode(FailOn.Error));
        Assert.Equal(1, result.ExitCode(FailOn.Warning));
    }

    [Fact]
    public async Task Check_OrphanTable_ReportsExtraTable()
    {
        using var db = ShopDatabase.Create();
        db.Execute("CREATE TABLE orders_backup_2026 (Id INTEGER, Total TEXT);");

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.ExtraTable, item.Kind);
        Assert.Equal("orders_backup_2026", item.ObjectPath);
    }

    [Fact]
    public async Task Check_DroppedIndex_ReportsMissingUniqueIndexAsError()
    {
        using var db = ShopDatabase.Create();
        db.Execute("DROP INDEX IX_Customers_Email;");

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.MissingIndex, item.Kind);
        Assert.Equal(DriftSeverity.Error, item.Severity);
        Assert.Equal(1, result.ExitCode(FailOn.Error));
    }

    [Fact]
    public async Task Check_AlteredColumnType_ReportsColumnTypeMismatch()
    {
        using var db = ShopDatabase.Create(s => s.Replace("\"Total\" TEXT NOT NULL", "\"Total\" REAL NOT NULL", StringComparison.Ordinal));

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.ColumnTypeMismatch, item.Kind);
        Assert.Equal("Orders.Total", item.ObjectPath);
        Assert.Equal("TEXT", item.Expected);
        Assert.Equal("REAL", item.Actual);
    }

    [Fact]
    public async Task Check_RelaxedNotNull_ReportsNullabilityMismatch()
    {
        using var db = ShopDatabase.Create(s => s.Replace("\"Email\" TEXT NOT NULL", "\"Email\" TEXT NULL", StringComparison.Ordinal));

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.NullabilityMismatch, item.Kind);
        Assert.Equal("NOT NULL", item.Expected);
        Assert.Equal("NULL", item.Actual);
    }

    [Fact]
    public async Task Check_ChangedDefault_ReportsDefaultValueMismatch()
    {
        using var db = ShopDatabase.Create(s => s.Replace("DEFAULT 1", "DEFAULT 0", StringComparison.Ordinal));

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.DefaultValueMismatch, item.Kind);
        Assert.Equal("Customers.IsActive", item.ObjectPath);
        Assert.Equal("1", item.Expected);
        Assert.Equal("0", item.Actual);
    }

    [Fact]
    public async Task Check_AddedNotNullColumnWithoutDefault_IsErrorBecauseInsertsFail()
    {
        using var db = ShopDatabase.Create(s => s.Replace("\"Note\" TEXT NULL", "\"Note\" TEXT NULL,\n    \"Region\" TEXT NOT NULL", StringComparison.Ordinal));

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.ExtraColumn, item.Kind);
        Assert.Equal(DriftSeverity.Error, item.Severity);
    }

    [Fact]
    public async Task Check_AddedNullableColumn_IsWarning()
    {
        using var db = ShopDatabase.Create();
        db.Execute("ALTER TABLE Customers ADD COLUMN LegacyCode TEXT NULL;");

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.ExtraColumn, item.Kind);
        Assert.Equal(DriftSeverity.Warning, item.Severity);
        Assert.Equal("Customers.LegacyCode", item.ObjectPath);
    }

    [Fact]
    public async Task Check_DroppedTable_ReportsMissingTable()
    {
        using var db = ShopDatabase.Create();
        db.Execute("DROP TABLE Orders;");

        var result = await CheckAsync(db);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.MissingTable, item.Kind);
        Assert.Equal(DriftSeverity.Error, item.Severity);
    }

    [Fact]
    public async Task Check_IgnoreRules_SuppressDbaObjects()
    {
        using var db = ShopDatabase.Create();
        db.Execute("CREATE INDEX IX_dba_Orders_Total ON Orders (Total);");
        db.Execute("CREATE TABLE dba_audit (Id INTEGER);");
        db.Execute("CREATE INDEX IX_dba_audit ON dba_audit (Id);");
        var rules = IgnoreRules.Parse("""
            ignore:
              - "dba_*"
              - pattern: "*.IX_dba_*"
                kinds: [ExtraIndex]
            """);

        var result = await CheckAsync(db, rules);

        Assert.Empty(result.Items);
        Assert.Equal(2, result.Ignored.Count);
    }

    [Fact]
    public async Task Check_MigrationsHistoryTable_IsNotReportedAsExtra()
    {
        using var db = ShopDatabase.Create();
        db.Execute("CREATE TABLE \"__EFMigrationsHistory\" (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT);");

        var result = await CheckAsync(db);

        Assert.Empty(result.Items);
    }

    [Fact]
    public void ModelSchemaReader_ProjectsTablesColumnsAndIndexes()
    {
        using var db = ShopDatabase.Create();

        var model = ModelSchemaReader.Read(db.Context);

        Assert.Equal(SqlDialect.Sqlite, model.Dialect);
        var customers = Assert.Single(model.Tables, t => t.Name == "Customers");
        Assert.Equal(["Id", "CreatedAt", "Email", "IsActive", "Name"], customers.Columns.Select(c => c.Name));
        var email = customers.FindColumn("Email")!;
        Assert.False(email.IsNullable);
        Assert.Equal("CURRENT_TIMESTAMP", customers.FindColumn("CreatedAt")!.DefaultSql);
        var index = Assert.Single(customers.Indexes);
        Assert.True(index.IsUnique);
        Assert.Equal(["Email"], index.Columns);
    }
}
