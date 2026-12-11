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
}
