using System.Diagnostics;

namespace SqlSchemaDriftWatch.Tests;

public class CatalogBuildKeyTests
{
    [Fact]
    public void Postgres_Build_KeepsTablesDifferingOnlyByCase()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.PostgreSql,
            Tables = [new CatalogTable("public", "Orders"), new CatalogTable("public", "orders")],
            Columns =
            [
                new CatalogColumn("public", "Orders", "UpperId", "integer", false),
                new CatalogColumn("public", "orders", "lowerId", "integer", false),
            ],
        };

        var schema = new PostgresSchemaReader().Build(dump);

        var upper = schema.Tables.Single(t => t.Name == "Orders");
        var lower = schema.Tables.Single(t => t.Name == "orders");
        Assert.Equal(["UpperId"], upper.Columns.Select(c => c.Name));
        Assert.Equal(["lowerId"], lower.Columns.Select(c => c.Name));
    }

    [Fact]
    public void Postgres_Build_SchemaDotNameIsNotAmbiguous()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.PostgreSql,
            Tables = [new CatalogTable("a.b", "c"), new CatalogTable("a", "b.c")],
            Columns =
            [
                new CatalogColumn("a.b", "c", "from_schema_with_dot", "integer", false),
                new CatalogColumn("a", "b.c", "from_table_with_dot", "integer", false),
            ],
        };

        var schema = new PostgresSchemaReader().Build(dump);

        var first = schema.Tables.Single(t => t.Schema == "a.b" && t.Name == "c");
        var second = schema.Tables.Single(t => t.Schema == "a" && t.Name == "b.c");
        Assert.Equal(["from_schema_with_dot"], first.Columns.Select(c => c.Name));
        Assert.Equal(["from_table_with_dot"], second.Columns.Select(c => c.Name));
    }

    [Fact]
    public void SqlServer_Build_MatchesRowsCaseInsensitively()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.SqlServer,
            Tables = [new CatalogTable("dbo", "Orders")],
            Columns = [new CatalogColumn("dbo", "ORDERS", "Id", "int", false)],
        };

        var schema = new SqlServerSchemaReader().Build(dump);

        var orders = Assert.Single(schema.Tables);
        Assert.Equal(["Id"], orders.Columns.Select(c => c.Name));
    }

    [Fact]
    public void Postgres_Build_2000TablesByFiftyColumns_CompletesQuickly()
    {
        var dump = new CatalogDump { Dialect = SqlDialect.PostgreSql };
        for (var t = 0; t < 2000; t++)
        {
            dump.Tables.Add(new CatalogTable("public", $"table_{t}"));
            for (var c = 0; c < 50; c++)
            {
                dump.Columns.Add(new CatalogColumn("public", $"table_{t}", $"column_{c}", "integer", false));
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var schema = new PostgresSchemaReader().Build(dump);
        stopwatch.Stop();

        Assert.Equal(2000, schema.Tables.Count);
        Assert.All(schema.Tables, table => Assert.Equal(50, table.Columns.Count));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Build took {stopwatch.Elapsed}.");
    }
}
