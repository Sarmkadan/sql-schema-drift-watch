namespace SqlSchemaDriftWatch.Tests;

public class SqlNormalizerTests
{
    [Theory]
    [InlineData("int4", "integer")]
    [InlineData("INTEGER", "integer")]
    [InlineData("varchar(100)", "character varying(100)")]
    [InlineData("character varying ( 100 )", "character varying(100)")]
    [InlineData("timestamptz", "timestamp with time zone")]
    [InlineData("decimal(18, 2)", "numeric(18,2)")]
    [InlineData("int4[]", "integer[]")]
    [InlineData("bool", "boolean")]
    public void NormalizeType_Postgres_MapsAliases(string input, string expected) =>
        Assert.Equal(expected, SqlNormalizer.NormalizeType(SqlDialect.PostgreSql, input));

    [Theory]
    [InlineData("timestamp with time zone", "timestamp with time zone")]
    [InlineData("timestamptz", "timestamp with time zone")]
    [InlineData("timestamp(6) with time zone", "timestamp(6) with time zone")]
    [InlineData("timestamptz(6)", "timestamp(6) with time zone")]
    [InlineData("timestamp", "timestamp without time zone")]
    [InlineData("timestamp without time zone", "timestamp without time zone")]
    [InlineData("time with time zone", "time with time zone")]
    [InlineData("timetz", "time with time zone")]
    [InlineData("time", "time without time zone")]
    [InlineData("public.\"MyEnum\"", "myenum")]
    [InlineData("billing.status", "billing.status")]
    [InlineData("timestamptz[]", "timestamp with time zone[]")]
    public void NormalizeType_Postgres_TimeZoneAndQualifiedNames(string input, string expected) =>
        Assert.Equal(expected, SqlNormalizer.NormalizeType(SqlDialect.PostgreSql, input));

    [Theory]
    [InlineData("NVARCHAR(MAX)", "nvarchar(max)")]
    [InlineData("numeric(10,2)", "decimal(10,2)")]
    [InlineData("decimal", "decimal(18,0)")]
    [InlineData("datetime2(7)", "datetime2")]
    [InlineData("datetime2(3)", "datetime2(3)")]
    [InlineData("integer", "int")]
    public void NormalizeType_SqlServer_MapsAliases(string input, string expected) =>
        Assert.Equal(expected, SqlNormalizer.NormalizeType(SqlDialect.SqlServer, input));

    [Fact]
    public void NormalizeType_Sqlite_IsCaseInsensitiveOnly()
    {
        Assert.Equal("text", SqlNormalizer.NormalizeType(SqlDialect.Sqlite, "TEXT"));
        Assert.NotEqual(SqlNormalizer.NormalizeType(SqlDialect.Sqlite, "INT"), SqlNormalizer.NormalizeType(SqlDialect.Sqlite, "INTEGER"));
    }

    [Theory]
    [InlineData(SqlDialect.SqlServer, "((0))", "0")]
    [InlineData(SqlDialect.SqlServer, "(getdate())", "getdate()")]
    [InlineData(SqlDialect.SqlServer, "(N'pending')", "'pending'")]
    [InlineData(SqlDialect.SqlServer, "CAST(1 AS bit)", "1")]
    [InlineData(SqlDialect.PostgreSql, "'pending'::character varying", "'pending'")]
    [InlineData(SqlDialect.PostgreSql, "'{}'::text[]", "'{}'")]
    [InlineData(SqlDialect.PostgreSql, "now()", "now()")]
    [InlineData(SqlDialect.Sqlite, "(CURRENT_TIMESTAMP)", "current_timestamp")]
    [InlineData(SqlDialect.Sqlite, "NULL", null)]
    [InlineData(SqlDialect.Sqlite, "  ", null)]
    public void NormalizeDefault_StripsWrappersAndCasts(SqlDialect dialect, string input, string? expected) =>
        Assert.Equal(expected, SqlNormalizer.NormalizeDefault(dialect, input));

    [Fact]
    public void NormalizeDefault_KeepsStringLiteralCase()
    {
        Assert.Equal("'Pending'", SqlNormalizer.NormalizeDefault(SqlDialect.PostgreSql, "'Pending'::text"));
        Assert.NotEqual(
            SqlNormalizer.NormalizeDefault(SqlDialect.Sqlite, "'Pending'"),
            SqlNormalizer.NormalizeDefault(SqlDialect.Sqlite, "'pending'"));
    }

    [Fact]
    public void NormalizeDefault_DoesNotStripNonEnclosingParentheses()
    {
        Assert.Equal("(1) + (2)", SqlNormalizer.NormalizeDefault(SqlDialect.SqlServer, "(1) + (2)"));
    }

    [Theory]
    [InlineData(SqlDialect.PostgreSql, "timestamp(3) with time zone", "timestamptz(3)", "timestamp(3) with time zone")]
    [InlineData(SqlDialect.PostgreSql, "timestamp(3) with time zone", "timestamp(3) with time zone", "timestamp(3) with time zone")]
    [InlineData(SqlDialect.PostgreSql, "time(6) without time zone", "time(6)", "time(6) without time zone")]
    [InlineData(SqlDialect.PostgreSql, "time(6) with time zone", "timetz(6)", "time(6) with time zone")]
    [InlineData(SqlDialect.PostgreSql, "character varying", "varchar", "character varying")]
    [InlineData(SqlDialect.PostgreSql, "double precision[]", "float8[]", "double precision[]")]
    public void NormalizeType_MatchesCatalogSpelling(SqlDialect dialect, string modelType, string catalogType, string expected)
    {
        Assert.Equal(expected, SqlNormalizer.NormalizeType(dialect, modelType));
        Assert.Equal(expected, SqlNormalizer.NormalizeType(dialect, catalogType));
        Assert.Empty(CompareColumn(dialect, modelType, null, catalogType, null));
    }

    [Theory]
    [InlineData(SqlDialect.PostgreSql, "0", "(0)::numeric(18,2)", "0")]
    [InlineData(SqlDialect.PostgreSql, "ARRAY[]", "ARRAY[]::text[]", "array[]")]
    [InlineData(SqlDialect.PostgreSql, "'it''s'", "'it''s'::text", "'it''s'")]
    [InlineData(SqlDialect.PostgreSql, "concat('A', 'b')", "CONCAT('A', 'b')", "concat('A', 'b')")]
    [InlineData(SqlDialect.SqlServer, "newsequentialid()", "(newsequentialid())", "newsequentialid()")]
    [InlineData(SqlDialect.SqlServer, "CAST(0 AS bit)", "(CONVERT([bit],(0)))", "0")]
    [InlineData(SqlDialect.SqlServer, "CAST(0.0 AS decimal(18,2))", "((0.0))", "0.0")]
    [InlineData(SqlDialect.SqlServer, "N'it''s (x)'", "(N'it''s (x)')", "'it''s (x)'")]
    [InlineData(SqlDialect.SqlServer, "'a(b)'", "('a(b)')", "'a(b)'")]
    [InlineData(SqlDialect.SqlServer, "''''''", "('''''')", "''''''")]
    [InlineData(SqlDialect.SqlServer, "('x'')')", "('x'')')", "'x'')'")]
    [InlineData(SqlDialect.SqlServer, "(')' + 'a')", "(')' + 'a')", "')' + 'a'")]
    [InlineData(SqlDialect.Sqlite, "'abc'", "'abc'", "'abc'")]
    [InlineData(SqlDialect.Sqlite, "'it''s'", "'it''s'", "'it''s'")]
    public void NormalizeDefault_MatchesCatalogSpelling(SqlDialect dialect, string modelDefault, string catalogDefault, string expected)
    {
        Assert.Equal(expected, SqlNormalizer.NormalizeDefault(dialect, modelDefault));
        Assert.Equal(expected, SqlNormalizer.NormalizeDefault(dialect, catalogDefault));
        Assert.Empty(CompareColumn(dialect, "int", modelDefault, "int", catalogDefault));
    }

    private static IReadOnlyList<DriftItem> CompareColumn(SqlDialect dialect, string modelType, string? modelDefault, string catalogType, string? catalogDefault)
    {
        var expected = new SchemaModel(dialect);
        expected.AddTable(null, "Items").Columns.Add(new SchemaColumn("Value", modelType, true, modelDefault));
        var actual = new SchemaModel(dialect);
        actual.AddTable(null, "Items").Columns.Add(new SchemaColumn("Value", catalogType, true, catalogDefault));
        return new SchemaComparer().Compare(expected, actual);
    }
}
