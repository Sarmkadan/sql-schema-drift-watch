using System.Text.RegularExpressions;

namespace SqlSchemaDriftWatch.Tests;

public class CatalogSqlTests
{
    private static string Projection(string sql)
    {
        var select = sql.IndexOf("SELECT", StringComparison.Ordinal) + "SELECT".Length;
        var from = sql.IndexOf("FROM", select, StringComparison.Ordinal);
        return Regex.Replace(sql[select..from].Trim(), @"\s+", " ");
    }

    [Fact]
    public void PostgresTablesSql_SkipsPartitionsAndExtensionTables()
    {
        var sql = PostgresSchemaReader.TablesSql;

        Assert.Contains("relispartition", sql);
        Assert.Contains("deptype = 'e'", sql);
        Assert.Contains("pg_toast", sql);
        Assert.DoesNotContain("information_schema.tables", sql);
    }

    [Fact]
    public void PostgresTablesSql_ReturnsSchemaThenName()
    {
        Assert.Equal("n.nspname, c.relname", Projection(PostgresSchemaReader.TablesSql));
    }

    [Fact]
    public void SqlServerTablesSql_SkipsTemporalHistory()
    {
        var sql = SqlServerSchemaReader.TablesSql;

        Assert.Contains("temporal_type <> 1", sql);
        Assert.Contains("is_ms_shipped = 0", sql);
    }

    [Fact]
    public void Build_IgnoresColumnsOfUnlistedTables()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.PostgreSql,
            Tables = { new CatalogTable("public", "orders") },
            Columns =
            {
                new CatalogColumn("public", "orders", "id", "integer", false),
                new CatalogColumn("public", "orders", "total", "numeric(18,2)", false),
                new CatalogColumn("public", "orders_2026_01", "id", "integer", false),
                new CatalogColumn("public", "orders_2026_01", "total", "numeric(18,2)", false),
            },
        };

        var schema = new PostgresSchemaReader().Build(dump);

        var table = Assert.Single(schema.Tables);
        Assert.Equal(["id", "total"], table.Columns.Select(c => c.Name));
    }
}
