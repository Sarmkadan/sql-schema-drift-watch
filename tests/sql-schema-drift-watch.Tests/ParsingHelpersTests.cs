using System.Globalization;

namespace SqlSchemaDriftWatch.Tests;

public class ParsingHelpersTests
{
    // Turkish has dotted/dotless i pairs: culture-sensitive ToLower() turns "INFO" into "ınfo".
    private static T InTurkishCulture<T>(Func<T> action)
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var tr = new CultureInfo("tr-TR");
            CultureInfo.CurrentCulture = tr;
            CultureInfo.CurrentUICulture = tr;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }

    [Theory]
    [InlineData("never", FailOn.Never)]
    [InlineData("none", FailOn.Never)]
    [InlineData("NEVER", FailOn.Never)]
    [InlineData("info", FailOn.Info)]
    [InlineData("INFO", FailOn.Info)]
    [InlineData("warning", FailOn.Warning)]
    [InlineData("warn", FailOn.Warning)]
    [InlineData("Warn", FailOn.Warning)]
    [InlineData("error", FailOn.Error)]
    public void ParseFailOn_AcceptsAllSpellings(string value, FailOn expected)
    {
        Assert.Equal(expected, DriftOutcome.ParseFailOn(value));
    }

    [Fact]
    public void ParseFailOn_Unknown_ThrowsWithAllowedValues()
    {
        var ex = Assert.Throws<FormatException>(() => DriftOutcome.ParseFailOn("fatal"));

        Assert.Contains("fatal", ex.Message);
        Assert.Contains("error, warning, info or never", ex.Message);
    }

    [Fact]
    public void ParseFailOn_TurkishCulture_UpperCaseInfo()
    {
        var (info, warning) = InTurkishCulture(() =>
            (DriftOutcome.ParseFailOn("INFO"), DriftOutcome.ParseFailOn("WARNING")));

        Assert.Equal(FailOn.Info, info);
        Assert.Equal(FailOn.Warning, warning);
    }

    [Theory]
    [InlineData(FailOn.Never, null, 0)]
    [InlineData(FailOn.Never, DriftSeverity.Info, 0)]
    [InlineData(FailOn.Never, DriftSeverity.Warning, 0)]
    [InlineData(FailOn.Never, DriftSeverity.Error, 0)]
    [InlineData(FailOn.Info, null, 0)]
    [InlineData(FailOn.Info, DriftSeverity.Info, 1)]
    [InlineData(FailOn.Info, DriftSeverity.Warning, 1)]
    [InlineData(FailOn.Info, DriftSeverity.Error, 1)]
    [InlineData(FailOn.Warning, null, 0)]
    [InlineData(FailOn.Warning, DriftSeverity.Info, 0)]
    [InlineData(FailOn.Warning, DriftSeverity.Warning, 1)]
    [InlineData(FailOn.Warning, DriftSeverity.Error, 1)]
    [InlineData(FailOn.Error, null, 0)]
    [InlineData(FailOn.Error, DriftSeverity.Info, 0)]
    [InlineData(FailOn.Error, DriftSeverity.Warning, 0)]
    [InlineData(FailOn.Error, DriftSeverity.Error, 1)]
    public void ExitCode_Matrix(FailOn failOn, DriftSeverity? highest, int expected)
    {
        // Every severity from Info up to the highest one present, so the threshold is tested against the maximum.
        var items = Enum.GetValues<DriftSeverity>()
            .Where(s => highest is not null && s <= highest)
            .Select(s => new DriftItem(DriftKind.ExtraTable, s, "t", "m"))
            .ToList();

        Assert.Equal(expected, DriftOutcome.ExitCode(items, failOn));
    }

    [Theory]
    [InlineData("table", ReportFormat.Table)]
    [InlineData("text", ReportFormat.Table)]
    [InlineData("TEXT", ReportFormat.Table)]
    [InlineData("json", ReportFormat.Json)]
    [InlineData("Sarif", ReportFormat.Sarif)]
    public void ParseFormat_AcceptsAliases(string value, ReportFormat expected)
    {
        Assert.Equal(expected, DriftReportWriter.ParseFormat(value));
    }

    [Fact]
    public void ParseFormat_TurkishCulture()
    {
        var format = InTurkishCulture(() => DriftReportWriter.ParseFormat("SARIF"));

        Assert.Equal(ReportFormat.Sarif, format);
    }

    [Fact]
    public void ParseFormat_Unknown_Throws()
    {
        Assert.Throws<FormatException>(() => DriftReportWriter.ParseFormat("xml"));
    }

    [Theory]
    [InlineData("sqlite", SqlDialect.Sqlite)]
    [InlineData("postgres", SqlDialect.PostgreSql)]
    [InlineData("postgresql", SqlDialect.PostgreSql)]
    [InlineData("npgsql", SqlDialect.PostgreSql)]
    [InlineData("sqlserver", SqlDialect.SqlServer)]
    [InlineData("mssql", SqlDialect.SqlServer)]
    [InlineData("MSSQL", SqlDialect.SqlServer)]
    public void DialectParse_Aliases(string value, SqlDialect expected)
    {
        Assert.Equal(expected, SqlDialectExtensions.Parse(value));
    }

    [Fact]
    public void DialectParse_TurkishCulture_UpperCaseSqlite()
    {
        var dialect = InTurkishCulture(() => SqlDialectExtensions.Parse("SQLITE"));

        Assert.Equal(SqlDialect.Sqlite, dialect);
    }

    [Fact]
    public void DialectParse_Unknown_Throws()
    {
        Assert.Throws<FormatException>(() => SqlDialectExtensions.Parse("oracle"));
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite", SqlDialect.Sqlite)]
    [InlineData("Npgsql.EntityFrameworkCore.PostgreSQL", SqlDialect.PostgreSql)]
    [InlineData("Microsoft.EntityFrameworkCore.SqlServer", SqlDialect.SqlServer)]
    public void FromProviderName_KnownProviders(string providerName, SqlDialect expected)
    {
        Assert.Equal(expected, SqlDialectExtensions.FromProviderName(providerName));
    }

    [Fact]
    public void FromProviderName_Null_ThrowsNotSupported()
    {
        Assert.Throws<NotSupportedException>(() => SqlDialectExtensions.FromProviderName(null));
    }

    [Fact]
    public void FromProviderName_Unknown_ThrowsNotSupportedWithProviderName()
    {
        var ex = Assert.Throws<NotSupportedException>(() => SqlDialectExtensions.FromProviderName("Oracle.EntityFrameworkCore"));

        Assert.Contains("Oracle.EntityFrameworkCore", ex.Message);
    }

    [Theory]
    [InlineData(SqlDialect.Sqlite, null)]
    [InlineData(SqlDialect.PostgreSql, "public")]
    [InlineData(SqlDialect.SqlServer, "dbo")]
    public void DefaultSchema_PerDialect(SqlDialect dialect, string? expected)
    {
        Assert.Equal(expected, dialect.DefaultSchema());
    }

    [Theory]
    [InlineData(DriftKind.MissingTable, "SD001")]
    [InlineData(DriftKind.ExtraTable, "SD002")]
    [InlineData(DriftKind.MissingColumn, "SD003")]
    [InlineData(DriftKind.ExtraColumn, "SD004")]
    [InlineData(DriftKind.ColumnTypeMismatch, "SD005")]
    [InlineData(DriftKind.NullabilityMismatch, "SD006")]
    [InlineData(DriftKind.DefaultValueMismatch, "SD007")]
    [InlineData(DriftKind.MissingIndex, "SD008")]
    [InlineData(DriftKind.ExtraIndex, "SD009")]
    [InlineData(DriftKind.IndexDefinitionMismatch, "SD010")]
    [InlineData(DriftKind.PendingModelChanges, "SD011")]
    public void RuleId_IsStablePerKind(DriftKind kind, string expected)
    {
        // SARIF code-scanning alert history is keyed by these ids: they must not shift when enum members are inserted.
        Assert.Equal(expected, DriftReportWriter.RuleId(kind));
    }
}
