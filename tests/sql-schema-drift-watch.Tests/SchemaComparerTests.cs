namespace SqlSchemaDriftWatch.Tests;

public class SchemaComparerTests
{
    private static SchemaModel Model(SqlDialect dialect, Action<SchemaTable> configure, string? schema = null, string name = "Orders")
    {
        var model = new SchemaModel(dialect);
        configure(model.AddTable(schema, name));
        return model;
    }

    [Fact]
    public void Compare_NullSchemaInModel_MatchesDefaultSchemaInDatabase()
    {
        var expected = Model(SqlDialect.SqlServer, t => t.Columns.Add(new SchemaColumn("Id", "int", false, null)));
        var actual = Model(SqlDialect.SqlServer, t => t.Columns.Add(new SchemaColumn("Id", "int", false, null, IsIdentity: true)), schema: "dbo");

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    [Fact]
    public void Compare_ExtraTablePathIncludesSchema()
    {
        var expected = new SchemaModel(SqlDialect.PostgreSql);
        var actual = Model(SqlDialect.PostgreSql, _ => { }, schema: "audit", name: "events");

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        Assert.Equal("audit.events", item.ObjectPath);
    }

    [Fact]
    public void Compare_IndexWithSameNameDifferentColumns_ReportsDefinitionMismatch()
    {
        var expected = Model(SqlDialect.PostgreSql, t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId"], false)));
        var actual = Model(SqlDialect.PostgreSql, t => t.Indexes.Add(new SchemaIndex("IX_Orders_Customer", ["CustomerId", "CreatedAt"], false)), schema: "public");

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        Assert.Equal(DriftKind.IndexDefinitionMismatch, item.Kind);
        Assert.Equal(DriftSeverity.Warning, item.Severity);
        Assert.Equal("public.Orders.IX_Orders_Customer", item.ObjectPath);
    }

    [Fact]
    public void Compare_RenamedIndexWithSameShape_IsNotDrift()
    {
        var expected = Model(SqlDialect.Sqlite, t => t.Indexes.Add(new SchemaIndex("AK_Orders_Number", ["Number"], true)));
        var actual = Model(SqlDialect.Sqlite, t => t.Indexes.Add(new SchemaIndex("sqlite_autoindex_Orders_1", ["Number"], true)));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    [Fact]
    public void Compare_IndexColumnOrderMatters()
    {
        var expected = Model(SqlDialect.Sqlite, t => t.Indexes.Add(new SchemaIndex("IX_a", ["A", "B"], false)));
        var actual = Model(SqlDialect.Sqlite, t => t.Indexes.Add(new SchemaIndex("IX_b", ["B", "A"], false)));

        var kinds = new SchemaComparer().Compare(expected, actual).Select(i => i.Kind).Order().ToList();
        Assert.Equal([DriftKind.MissingIndex, DriftKind.ExtraIndex], kinds);
    }

    [Fact]
    public void Compare_IdentityColumnWithSequenceDefault_IsNotDefaultDrift()
    {
        var expected = Model(SqlDialect.PostgreSql, t => t.Columns.Add(new SchemaColumn("Id", "integer", false, null)));
        var actual = Model(SqlDialect.PostgreSql, t => t.Columns.Add(new SchemaColumn("Id", "int4", false, "generated", IsIdentity: true)));

        Assert.Empty(new SchemaComparer().Compare(expected, actual));
    }

    [Fact]
    public void Compare_MissingColumn_IsError()
    {
        var expected = Model(SqlDialect.Sqlite, t => t.Columns.Add(new SchemaColumn("Note", "TEXT", true, null)));
        var actual = Model(SqlDialect.Sqlite, _ => { });

        var item = Assert.Single(new SchemaComparer().Compare(expected, actual));
        Assert.Equal(DriftKind.MissingColumn, item.Kind);
        Assert.Equal(DriftSeverity.Error, item.Severity);
        Assert.Equal("Orders.Note", item.ObjectPath);
    }

    [Fact]
    public void ExitCode_RespectsThreshold()
    {
        DriftItem[] items = [new(DriftKind.ExtraTable, DriftSeverity.Warning, "t", "m")];

        Assert.Equal(0, DriftOutcome.ExitCode(items, FailOn.Error));
        Assert.Equal(1, DriftOutcome.ExitCode(items, FailOn.Warning));
        Assert.Equal(0, DriftOutcome.ExitCode(items, FailOn.Never));
        Assert.Equal(0, DriftOutcome.ExitCode([], FailOn.Info));
        Assert.Throws<FormatException>(() => DriftOutcome.ParseFailOn("sometimes"));
    }
}
