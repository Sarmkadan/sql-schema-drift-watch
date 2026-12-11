namespace SqlSchemaDriftWatch.Tests;

public class SchemaComparerMatrixTests
{
    private static SchemaModel Build(SqlDialect dialect, string? schema, string table, Action<SchemaTable> configure)
    {
        var model = new SchemaModel(dialect);
        configure(model.AddTable(schema, table));
        return model;
    }

    private static SchemaColumn IdColumn() => new("Id", "int", false, null, IsIdentity: true);

    private static void AssertItem(DriftItem item, DriftKind kind, DriftSeverity severity, string path)
    {
        Assert.Equal(kind, item.Kind);
        Assert.Equal(severity, item.Severity);
        Assert.Equal(path, item.ObjectPath);
    }

    [Theory]
    [InlineData(false, null, false, DriftSeverity.Error)]
    [InlineData(false, "0", false, DriftSeverity.Warning)]
    [InlineData(true, null, false, DriftSeverity.Warning)]
    [InlineData(false, null, true, DriftSeverity.Warning)]
    public void ExtraColumn_SeverityIsErrorOnlyWhenInsertsWouldFail(bool nullable, string? defaultSql, bool isIdentity, DriftSeverity severity)
    {
        var expected = Build(SqlDialect.SqlServer, null, "Orders", t => t.Columns.Add(IdColumn()));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t =>
        {
            t.Columns.Add(IdColumn());
            t.Columns.Add(new SchemaColumn("Extra", "int", nullable, defaultSql, isIdentity));
        });

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraColumn, severity, "dbo.Orders.Extra");
    }

    [Theory]
    [InlineData(false, DriftSeverity.Warning)]
    [InlineData(true, DriftSeverity.Error)]
    public void MissingIndex_SeverityFollowsExpectedUniqueness(bool unique, DriftSeverity severity)
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId"], unique)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", _ => { });

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.MissingIndex, severity, "dbo.Orders.IX_Orders_Customer");
    }

    [Theory]
    [InlineData(false, DriftSeverity.Warning)]
    [InlineData(true, DriftSeverity.Error)]
    public void ExtraIndex_SeverityFollowsLiveUniqueness(bool unique, DriftSeverity severity)
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", _ => { });
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId"], unique)));

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraIndex, severity, "dbo.Orders.IX_Orders_Customer");
    }

    [Theory]
    [InlineData(false, false, DriftSeverity.Warning)]
    [InlineData(true, false, DriftSeverity.Error)]
    [InlineData(false, true, DriftSeverity.Error)]
    [InlineData(true, true, DriftSeverity.Error)]
    public void IndexDefinitionMismatch_ErrorWhenEitherSideIsUnique(bool expectedUnique, bool liveUnique, DriftSeverity severity)
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId"], expectedUnique)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId", "CreatedAt"], liveUnique)));

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.IndexDefinitionMismatch, severity, "dbo.Orders.IX_Orders_Customer");
    }

    [Fact]
    public void Index_RenamedWithSameShapeAndUniqueness_IsNotDrift()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("AK_Orders_Number", ["Number"], true)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("UQ__Orders__1A2B3C", ["Number"], true)));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    // Current behaviour: the renamed expected index IX_a shape-matches IX_b and consumes it, so IX_b is not
    // reported. IX_c has different keys, so it is the only ExtraIndex.
    [Fact]
    public void Index_ShapeMatchConsumesLiveIndex_NotAlsoReportedAsExtra()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_a", ["Customer"], false)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t =>
        {
            t.Indexes.Add(new SchemaIndex("IX_b", ["Customer"], false));
            t.Indexes.Add(new SchemaIndex("IX_c", ["Other"], false));
        });

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraIndex, DriftSeverity.Warning, "dbo.Orders.IX_c");
    }

    // Current behaviour: the first expected index claims the only live shape match; the second one has nothing
    // left to match and is the single MissingIndex.
    [Fact]
    public void Index_TwoExpectedSameShapeOneLive_ReportsExactlyOneMissing()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t =>
        {
            t.Indexes.Add(new SchemaIndex("IX_a", ["Customer"], false));
            t.Indexes.Add(new SchemaIndex("IX_b", ["Customer"], false));
        });
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_c", ["Customer"], false)));

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.MissingIndex, DriftSeverity.Warning, "dbo.Orders.IX_b");
    }

    [Theory]
    [InlineData("__EFMigrationsHistory")]
    [InlineData("__efmigrationshistory")]
    [InlineData("__EFMIGRATIONSLOCK")]
    public void InfrastructureTable_IsNeverExtra(string name)
    {
        var expected = new SchemaModel(SqlDialect.SqlServer);
        var actual = Build(SqlDialect.SqlServer, "dbo", name, t => t.Columns.Add(IdColumn()));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    [Fact]
    public void InfrastructureTables_CallerAddedName_IsNeverExtra()
    {
        var comparer = new SchemaComparer();
        comparer.InfrastructureTables.Add("__RefactorLog");

        var expected = new SchemaModel(SqlDialect.SqlServer);
        var actual = Build(SqlDialect.SqlServer, "dbo", "__RefactorLog", t => t.Columns.Add(IdColumn()));

        Assert.Empty(comparer.Compare(expected, actual));
    }

    [Fact]
    public void InfrastructureTables_Cleared_ReportsMigrationsHistoryAsExtra()
    {
        var comparer = new SchemaComparer();
        comparer.InfrastructureTables.Clear();

        var expected = new SchemaModel(SqlDialect.SqlServer);
        var actual = Build(SqlDialect.SqlServer, "dbo", "__EFMigrationsHistory", t => t.Columns.Add(IdColumn()));

        var item = Assert.Single(comparer.Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraTable, DriftSeverity.Warning, "dbo.__EFMigrationsHistory");
    }

    [Fact]
    public void NameMatching_IsCaseInsensitiveForTables()
    {
        var expected = Build(SqlDialect.SqlServer, null, "Orders", t => t.Columns.Add(IdColumn()));
        var actual = Build(SqlDialect.SqlServer, "dbo", "ORDERS", t => t.Columns.Add(IdColumn()));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    [Fact]
    public void NameMatching_IsCaseInsensitiveForColumns()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Id", "int", false, null)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("id", "int", false, null)));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    [Fact]
    public void NameMatching_IsCaseInsensitiveForIndexesAndTheirColumns()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId"], false)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Indexes.Add(new SchemaIndex("ix_orders_customer", ["customerid"], false)));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    // Current behaviour: one column with both a type and a nullability difference produces two separate items,
    // type first, both Error.
    [Fact]
    public void Column_TypeAndNullabilityMismatch_ReportsTwoItems()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Total", "int", false, null)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Total", "nvarchar(50)", true, null)));

        var items = new SchemaComparer().Compare(expected, actual);

        Assert.Collection(items,
            first => AssertItem(first, DriftKind.ColumnTypeMismatch, DriftSeverity.Error, "dbo.Orders.Total"),
            second => AssertItem(second, DriftKind.NullabilityMismatch, DriftSeverity.Error, "dbo.Orders.Total"));
    }

    [Fact]
    public void NullabilityMismatch_UsesNullWordingAndCarriesExpectedAndActual()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Total", "int", true, null)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Total", "int", false, null)));

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.NullabilityMismatch, DriftSeverity.Error, "dbo.Orders.Total");
        Assert.Equal("Column dbo.Orders.Total is NOT NULL in the database, the model expects NULL.", item.Message);
        Assert.Equal("NULL", item.Expected);
        Assert.Equal("NOT NULL", item.Actual);
    }

    [Fact]
    public void MissingColumn_CarriesStoreTypeAsExpected()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Note", "nvarchar(200)", true, null)));
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", _ => { });

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.MissingColumn, DriftSeverity.Error, "dbo.Orders.Note");
        Assert.Equal("nvarchar(200)", item.Expected);
    }

    [Fact]
    public void ExtraColumn_CarriesStoreTypeAsActual()
    {
        var expected = Build(SqlDialect.SqlServer, "dbo", "Orders", _ => { });
        var actual = Build(SqlDialect.SqlServer, "dbo", "Orders", t => t.Columns.Add(new SchemaColumn("Note", "nvarchar(200)", true, null)));

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraColumn, DriftSeverity.Warning, "dbo.Orders.Note");
        Assert.Equal("nvarchar(200)", item.Actual);
    }

    // Current behaviour: items follow model order (table, then its columns, then its indexes), with live-only
    // tables appended after every model table.
    [Fact]
    public void Ordering_FollowsModelTablesThenColumnsThenIndexes_LiveOnlyTablesLast()
    {
        var expected = new SchemaModel(SqlDialect.SqlServer);
        var alpha = expected.AddTable("dbo", "Alpha");
        alpha.Columns.Add(new SchemaColumn("Name", "nvarchar(50)", false, null));
        alpha.Indexes.Add(new SchemaIndex("IX_Alpha_Name", ["Name"], false));
        expected.AddTable("dbo", "Beta").Columns.Add(new SchemaColumn("Id", "int", false, null));

        var actual = new SchemaModel(SqlDialect.SqlServer);
        var liveAlpha = actual.AddTable("dbo", "Alpha");
        liveAlpha.Columns.Add(new SchemaColumn("Extra", "int", true, null));
        liveAlpha.Indexes.Add(new SchemaIndex("IX_Alpha_Other", ["Extra"], false));
        actual.AddTable("dbo", "Zeta").Columns.Add(new SchemaColumn("Id", "int", false, null));

        Assert.Collection(new SchemaComparer().Compare(expected, actual),
            i => AssertItem(i, DriftKind.MissingColumn, DriftSeverity.Error, "dbo.Alpha.Name"),
            i => AssertItem(i, DriftKind.ExtraColumn, DriftSeverity.Warning, "dbo.Alpha.Extra"),
            i => AssertItem(i, DriftKind.MissingIndex, DriftSeverity.Warning, "dbo.Alpha.IX_Alpha_Name"),
            i => AssertItem(i, DriftKind.ExtraIndex, DriftSeverity.Warning, "dbo.Alpha.IX_Alpha_Other"),
            i => AssertItem(i, DriftKind.MissingTable, DriftSeverity.Error, "dbo.Beta"),
            i => AssertItem(i, DriftKind.ExtraTable, DriftSeverity.Warning, "dbo.Zeta"));
    }

    [Fact]
    public void Sqlite_NoSchema_ExtraNotNullColumn_IsErrorWithUnqualifiedPath()
    {
        var expected = Build(SqlDialect.Sqlite, null, "Orders", t => t.Columns.Add(IdColumn()));
        var actual = Build(SqlDialect.Sqlite, null, "Orders", t =>
        {
            t.Columns.Add(IdColumn());
            t.Columns.Add(new SchemaColumn("Code", "TEXT", false, null));
        });

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraColumn, DriftSeverity.Error, "Orders.Code");
    }

    [Fact]
    public void Sqlite_NoSchema_ExtraTable_HasUnqualifiedPath()
    {
        var expected = new SchemaModel(SqlDialect.Sqlite);
        var actual = Build(SqlDialect.Sqlite, null, "Audit", t => t.Columns.Add(IdColumn()));

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        AssertItem(item, DriftKind.ExtraTable, DriftSeverity.Warning, "Audit");
    }
}
