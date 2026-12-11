namespace SqlSchemaDriftWatch.Tests;

public class CatalogBuildMatrixTests
{
    private static string SqlServerStoreType(string dataType, int? maxLength, int? precision, int? scale)
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.SqlServer,
            Tables = { new CatalogTable("dbo", "T") },
            Columns = { new CatalogColumn("dbo", "T", "C", dataType, true, MaxLength: maxLength, Precision: precision, Scale: scale) },
        };

        var schema = new SqlServerSchemaReader().Build(dump);

        return schema.FindTable("dbo", "T")!.FindColumn("C")!.StoreType;
    }

    [Theory]
    [InlineData("nchar", 20, 0, 0, "nchar(10)")]
    [InlineData("NVARCHAR", 400, 0, 0, "nvarchar(200)")]
    [InlineData("nvarchar", -1, 0, 0, "nvarchar(max)")]
    [InlineData("nvarchar", null, null, null, "nvarchar")]
    [InlineData("varchar", -1, 0, 0, "varchar(max)")]
    [InlineData("char", 3, 0, 0, "char(3)")]
    [InlineData("varbinary", -1, 0, 0, "varbinary(max)")]
    [InlineData("varbinary", 64, 0, 0, "varbinary(64)")]
    [InlineData("binary", 16, 0, 0, "binary(16)")]
    [InlineData("numeric", 9, 10, 2, "numeric(10,2)")]
    [InlineData("decimal", 9, 18, null, "decimal(18,0)")]
    [InlineData("decimal", null, null, null, "decimal")]
    [InlineData("time", 5, 16, 7, "time")]
    [InlineData("time", 4, 12, 3, "time(3)")]
    [InlineData("datetimeoffset", 10, 34, 7, "datetimeoffset")]
    [InlineData("datetimeoffset", 8, 26, 0, "datetimeoffset(0)")]
    [InlineData("datetime2", null, null, null, "datetime2")]
    [InlineData("Geography", -1, 0, 0, "geography")]
    [InlineData("timestamp", 8, 0, 0, "timestamp")]
    public void SqlServer_FormatType(string dataType, int? maxLength, int? precision, int? scale, string expected)
    {
        Assert.Equal(expected, SqlServerStoreType(dataType, maxLength, precision, scale));
    }

    [Fact]
    public void SqlServer_FormattedTypes_CompareEqualToEfStoreTypes()
    {
        var pairs = new (string EfType, string DataType, int? MaxLength, int? Precision, int? Scale)[]
        {
            ("decimal(18,2)", "numeric", 9, 18, 2),
            ("rowversion", "timestamp", 8, 0, 0),
            ("datetime2", "datetime2", null, null, 7),
            ("nvarchar(max)", "nvarchar", -1, 0, 0),
        };

        foreach (var (efType, dataType, maxLength, precision, scale) in pairs)
        {
            var built = SqlServerStoreType(dataType, maxLength, precision, scale);

            Assert.Equal(
                SqlNormalizer.NormalizeType(SqlDialect.SqlServer, efType),
                SqlNormalizer.NormalizeType(SqlDialect.SqlServer, built));
        }
    }

    [Fact]
    public void Build_DropsSystemSchemaTables()
    {
        var sqlServer = new CatalogDump
        {
            Dialect = SqlDialect.SqlServer,
            Tables = { new CatalogTable("sys", "x"), new CatalogTable("INFORMATION_SCHEMA", "y"), new CatalogTable("dbo", "T") },
        };
        var postgres = new CatalogDump
        {
            Dialect = SqlDialect.PostgreSql,
            Tables =
            {
                new CatalogTable("pg_catalog", "a"),
                new CatalogTable("information_schema", "b"),
                new CatalogTable("pg_toast_temp_1", "c"),
                new CatalogTable("public", "t"),
            },
        };

        var sqlServerSchema = new SqlServerSchemaReader().Build(sqlServer);
        var postgresSchema = new PostgresSchemaReader().Build(postgres);

        Assert.Equal(["T"], sqlServerSchema.Tables.Select(t => t.Name));
        Assert.Equal(["t"], postgresSchema.Tables.Select(t => t.Name));
    }

    [Fact]
    public void Build_DropsColumnsAndIndexesOfUnknownTables()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.SqlServer,
            Tables = { new CatalogTable("dbo", "T") },
            Columns =
            {
                new CatalogColumn("dbo", "T", "C", "int", false),
                new CatalogColumn("dbo", "Ghost", "G", "int", false),
                new CatalogColumn("sys", "x", "S", "int", false),
            },
            Indexes =
            {
                new CatalogIndex("dbo", "Ghost", "IX_Ghost", false, false, ["G"]),
                new CatalogIndex("sys", "x", "IX_sys", false, false, ["S"]),
            },
        };

        var schema = new SqlServerSchemaReader().Build(dump);

        var table = Assert.Single(schema.Tables);
        Assert.Equal(["C"], table.Columns.Select(c => c.Name));
        Assert.Empty(table.Indexes);
    }

    [Fact]
    public void Build_PrimaryKeyIndexIsNotASecondaryIndex()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.SqlServer,
            Tables = { new CatalogTable("dbo", "T") },
            Columns = { new CatalogColumn("dbo", "T", "Id", "int", false) },
            Indexes =
            {
                new CatalogIndex("dbo", "T", "PK_T", true, true, ["Id"]),
                new CatalogIndex("dbo", "T", "IX_T_Id", false, false, ["Id"]),
            },
        };

        var table = new SqlServerSchemaReader().Build(dump).FindTable("dbo", "T")!;

        Assert.Equal(["IX_T_Id"], table.Indexes.Select(i => i.Name));
    }

    [Fact]
    public void Build_TableKeysAreCaseInsensitive()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.SqlServer,
            Tables = { new CatalogTable("dbo", "Orders") },
            Columns = { new CatalogColumn("dbo", "ORDERS", "Id", "int", false) },
        };

        var table = new SqlServerSchemaReader().Build(dump).FindTable("dbo", "Orders")!;

        Assert.Equal(["Id"], table.Columns.Select(c => c.Name));
    }

    [Fact]
    public void Postgres_FormatDefault_DropsSequenceDefaultsOnly()
    {
        var dump = new CatalogDump
        {
            Dialect = SqlDialect.PostgreSql,
            Tables = { new CatalogTable("public", "t") },
            Columns =
            {
                new CatalogColumn("public", "t", "a", "integer", false, "nextval('orders_id_seq'::regclass)"),
                new CatalogColumn("public", "t", "b", "integer", false, "NEXTVAL('s')"),
                new CatalogColumn("public", "t", "c", "timestamp with time zone", false, "now()"),
                new CatalogColumn("public", "t", "d", "text", false, "'nextval('::text"),
            },
        };

        var table = new PostgresSchemaReader().Build(dump).FindTable("public", "t")!;

        Assert.Null(table.FindColumn("a")!.DefaultSql);
        Assert.Null(table.FindColumn("b")!.DefaultSql);
        Assert.Equal("now()", table.FindColumn("c")!.DefaultSql);
        Assert.Equal("'nextval('::text", table.FindColumn("d")!.DefaultSql);
    }
}
