namespace SqlSchemaDriftWatch.Tests;

public class CatalogDumpValidationTests
{
    [Fact]
    public void FromJson_MalformedJson_ThrowsFormatException()
    {
        var ex = Assert.Throws<FormatException>(() => CatalogDump.FromJson("{ \"tables\": ["));

        Assert.Contains("not valid JSON", ex.Message);
        Assert.IsType<System.Text.Json.JsonException>(ex.InnerException);
    }

    [Fact]
    public void FromJson_NullCollections_BecomeEmpty()
    {
        var dump = CatalogDump.FromJson("{\"dialect\":\"SqlServer\",\"tables\":null,\"columns\":null,\"indexes\":null}");

        Assert.Empty(dump.Tables);
        Assert.Empty(dump.Columns);
        Assert.Empty(dump.Indexes);
        Assert.Empty(new SqlServerSchemaReader().Build(dump).Tables);
    }

    [Fact]
    public void FromJson_ColumnWithoutName_ReportsPosition()
    {
        const string json = """
            {
              "dialect": "SqlServer",
              "tables": [{ "schema": "dbo", "name": "Customers" }],
              "columns": [
                { "schema": "dbo", "table": "Customers", "name": "Id", "dataType": "int", "isNullable": false },
                { "schema": "dbo", "table": "Customers", "dataType": "int", "isNullable": false }
              ]
            }
            """;

        var ex = Assert.Throws<FormatException>(() => CatalogDump.FromJson(json));

        Assert.Contains("columns[1]", ex.Message);
    }

    [Fact]
    public void FromJson_IndexWithNullColumns_Throws()
    {
        const string json = """
            {
              "dialect": "PostgreSql",
              "indexes": [{ "schema": "public", "table": "orders", "name": "ix_orders", "isUnique": false, "isPrimary": false, "columns": null }]
            }
            """;

        var ex = Assert.Throws<FormatException>(() => CatalogDump.FromJson(json));

        Assert.Contains("indexes[0]", ex.Message);
        Assert.Contains("'columns'", ex.Message);
    }

    [Fact]
    public void FromJson_UndefinedDialect_Throws()
    {
        var ex = Assert.Throws<FormatException>(() => CatalogDump.FromJson("{\"dialect\": 7}"));

        Assert.Contains("dialect 7", ex.Message);
    }

    [Fact]
    public void FromJson_NullLiteral_Throws()
    {
        var ex = Assert.Throws<FormatException>(() => CatalogDump.FromJson("null"));

        Assert.Equal("Catalog dump is empty.", ex.Message);
    }

    [Fact]
    public void FromJson_ExistingFixtures_StillLoad()
    {
        foreach (var name in new[] { "postgres-catalog.json", "sqlserver-catalog.json" })
        {
            var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

            var dump = CatalogDump.FromJson(json);
            var copy = CatalogDump.FromJson(dump.ToJson());

            Assert.Equal(dump.ToJson(), copy.ToJson());
            Assert.Equal(dump.Tables.Count, copy.Tables.Count);
            Assert.Equal(dump.Columns.Count, copy.Columns.Count);
            Assert.Equal(dump.Indexes.Count, copy.Indexes.Count);
        }
    }
}
