using System.Globalization;

namespace SqlSchemaDriftWatch.Tests;

public class SqlDialectTests
{
    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite", SqlDialect.Sqlite)]
    [InlineData("MICROSOFT.ENTITYFRAMEWORKCORE.SQLITE", SqlDialect.Sqlite)]
    [InlineData("Npgsql.EntityFrameworkCore.PostgreSQL", SqlDialect.PostgreSql)]
    [InlineData("npgsql.entityframeworkcore.postgresql", SqlDialect.PostgreSql)]
    [InlineData("Microsoft.EntityFrameworkCore.SqlServer", SqlDialect.SqlServer)]
    [InlineData("microsoft.entityframeworkcore.sqlserver", SqlDialect.SqlServer)]
    public void FromProviderName_MapsKnownProviders(string providerName, SqlDialect expected)
    {
        Assert.Equal(expected, SqlDialectExtensions.FromProviderName(providerName));
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.InMemory")]
    [InlineData("Oracle.EntityFrameworkCore")]
    [InlineData("Microsoft.EntityFrameworkCore.Cosmos")]
    [InlineData("")]
    public void FromProviderName_RejectsOtherProviders(string providerName)
    {
        var ex = Assert.Throws<NotSupportedException>(() => SqlDialectExtensions.FromProviderName(providerName));

        Assert.Contains("Supported: SQLite, PostgreSQL (Npgsql), SQL Server.", ex.Message);
        Assert.Contains($"'{providerName}'", ex.Message);
    }

    [Fact]
    public void FromProviderName_NullProvider_ThrowsNotSupported()
    {
        var ex = Assert.Throws<NotSupportedException>(() => SqlDialectExtensions.FromProviderName(null));

        Assert.Equal("The DbContext has no configured database provider.", ex.Message);
    }

    [Theory]
    [InlineData("sqlite", SqlDialect.Sqlite)]
    [InlineData("SQLite", SqlDialect.Sqlite)]
    [InlineData("postgres", SqlDialect.PostgreSql)]
    [InlineData("Postgres", SqlDialect.PostgreSql)]
    [InlineData("POSTGRESQL", SqlDialect.PostgreSql)]
    [InlineData("npgsql", SqlDialect.PostgreSql)]
    [InlineData("MsSql", SqlDialect.SqlServer)]
    [InlineData("SqlServer", SqlDialect.SqlServer)]
    public void Parse_AcceptsAliasesCaseInsensitively(string value, SqlDialect expected)
    {
        Assert.Equal(expected, SqlDialectExtensions.Parse(value));
    }

    [Theory]
    [InlineData("oracle")]
    [InlineData("")]
    public void Parse_UnknownValue_ThrowsFormatException(string value)
    {
        var ex = Assert.Throws<FormatException>(() => SqlDialectExtensions.Parse(value));

        Assert.Equal($"Unknown dialect '{value}'. Use sqlite, postgres or sqlserver.", ex.Message);
    }

    [Fact]
    public void Parse_UsesInvariantCulture()
    {
        // Under tr-TR, culture-sensitive lower-casing maps "I" to dotless "ı", so "SQLITE" would not match.
        // Parse uses ToLowerInvariant, so these must keep resolving with the Turkish culture active.
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            Assert.Equal(SqlDialect.SqlServer, SqlDialectExtensions.Parse("SQLSERVER"));
            Assert.Equal(SqlDialect.PostgreSql, SqlDialectExtensions.Parse("POSTGRES"));
            Assert.Equal(SqlDialect.Sqlite, SqlDialectExtensions.Parse("SQLITE"));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void DefaultSchema_PerDialect()
    {
        Assert.Equal("public", SqlDialect.PostgreSql.DefaultSchema());
        Assert.Equal("dbo", SqlDialect.SqlServer.DefaultSchema());
        Assert.Null(SqlDialect.Sqlite.DefaultSchema());
    }

    [Fact]
    public void DatabaseSchemaReaders_EveryDialectHasMatchingReader()
    {
        foreach (var dialect in Enum.GetValues<SqlDialect>())
        {
            var reader = DatabaseSchemaReaders.For(dialect);

            Assert.NotNull(reader);
            Assert.Equal(dialect, reader.Dialect);
        }
    }
}
