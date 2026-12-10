using System.Text.Json;
using SqlSchemaDriftWatch.Cli;

namespace SqlSchemaDriftWatch.Tests;

[Collection(ConsoleRedirectGroup.Name)]
public class ReportAndCliTests
{
    private static DriftCheckResult Sample() => new(
        SqlDialect.PostgreSql,
        [
            new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "public.orders.ix_dba", "Index exists only in the database.", Actual: "(total)"),
            new DriftItem(DriftKind.ColumnTypeMismatch, DriftSeverity.Error, "public.orders.total", "Type differs.", "numeric(18,2)", "numeric(12,2)"),
        ],
        [new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "public.dba_audit", "Extra table.")]);

    [Fact]
    public void Json_ContainsSummaryAndItems()
    {
        var writer = new StringWriter();
        DriftReportWriter.WriteJson(Sample(), writer);

        using var doc = JsonDocument.Parse(writer.ToString());
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("summary").GetProperty("errors").GetInt32());
        Assert.Equal(1, root.GetProperty("summary").GetProperty("ignored").GetInt32());
        Assert.Equal("numeric(12,2)", root.GetProperty("items")[1].GetProperty("actual").GetString());
    }

    [Fact]
    public void Sarif_IsVersion210WithRulesAndLevels()
    {
        var writer = new StringWriter();
        DriftReportWriter.WriteSarif(Sample(), writer);

        using var doc = JsonDocument.Parse(writer.ToString());
        var run = doc.RootElement.GetProperty("runs")[0];
        Assert.Equal("2.1.0", doc.RootElement.GetProperty("version").GetString());
        Assert.Equal(2, run.GetProperty("tool").GetProperty("driver").GetProperty("rules").GetArrayLength());
        var results = run.GetProperty("results");
        Assert.Equal("warning", results[0].GetProperty("level").GetString());
        Assert.Equal("error", results[1].GetProperty("level").GetString());
        var ruleIndex = results[1].GetProperty("ruleIndex").GetInt32();
        Assert.Equal(results[1].GetProperty("ruleId").GetString(), run.GetProperty("tool").GetProperty("driver").GetProperty("rules")[ruleIndex].GetProperty("id").GetString());
        Assert.Equal("public.orders.total", results[1].GetProperty("locations")[0].GetProperty("logicalLocations")[0].GetProperty("fullyQualifiedName").GetString());
    }

    [Fact]
    public void Table_SortsErrorsFirstAndPrintsSummary()
    {
        var writer = new StringWriter();
        DriftReportWriter.WriteTable(Sample(), writer);
        var lines = writer.ToString().Split('\n');

        Assert.StartsWith("SEVERITY", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("error", lines[2], StringComparison.Ordinal);
        Assert.Contains("2 drift item(s): 1 error(s), 1 warning(s), 1 ignored.", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Table_EmptyResult_SaysClean()
    {
        var writer = new StringWriter();
        DriftReportWriter.WriteTable(new DriftCheckResult(SqlDialect.Sqlite, [], []), writer);

        Assert.Equal("No schema drift found (0 ignored).", writer.ToString().Trim());
    }

    [Fact]
    public void Table_EscapesControlCharactersFromDatabaseNames()
    {
        var result = new DriftCheckResult(
            SqlDialect.PostgreSql,
            [new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "public.x\n::error::pwned", "bad \u001b[2J default\r\n")],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteTable(result, writer);
        var output = writer.ToString();

        Assert.Contains(@"public.x\n::error::pwned", output, StringComparison.Ordinal);
        Assert.Contains("\\u001B[2J", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", output, StringComparison.Ordinal);
        Assert.All(output.Split('\n'), line => Assert.False(line.StartsWith("::", StringComparison.Ordinal)));
    }

    [Fact]
    public void Table_ColumnsStayAlignedAfterEscaping()
    {
        var result = new DriftCheckResult(
            SqlDialect.PostgreSql,
            [
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "public.a\nb", "first"),
                new DriftItem(DriftKind.MissingTable, DriftSeverity.Error, "public.orders", "second"),
            ],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteTable(result, writer);
        var lines = writer.ToString().Split('\n');

        var kindColumn = lines[0].IndexOf("KIND", StringComparison.Ordinal);
        Assert.True(kindColumn > 0);
        Assert.Equal("MissingTable", lines[2].Substring(kindColumn, "MissingTable".Length));
        Assert.Equal("ExtraTable", lines[3].Substring(kindColumn, "ExtraTable".Length));
        Assert.Equal(string.Empty, lines[4].TrimEnd('\r'));
    }

    [Fact]
    public void Table_FooterCountsInfoItemsWhenPresent()
    {
        var result = new DriftCheckResult(
            SqlDialect.PostgreSql,
            [
                new DriftItem(DriftKind.ExtraColumn, DriftSeverity.Error, "public.a.x", "e"),
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "public.b", "w"),
                new DriftItem(DriftKind.PendingModelChanges, DriftSeverity.Info, "public.c", "i"),
            ],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteTable(result, writer);

        Assert.Contains("3 drift item(s): 1 error(s), 1 warning(s), 1 info(s), 0 ignored.", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CliArguments_ParsesBothOptionStyles()
    {
        var args = CliArguments.Parse(["check", "--assembly", "App.dll", "--context=AppDb", "--fail-on", "warning"]);

        Assert.Equal("check", args.Command);
        Assert.Equal("App.dll", args.Require("assembly"));
        Assert.Equal("AppDb", args.Get("context"));
        Assert.Null(args.Get("connection"));
        Assert.Throws<FormatException>(() => args.Require("ignore"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("deploy")]
    [InlineData("check --assembly")]
    [InlineData("check --bogus 1")]
    [InlineData("check stray")]
    public void CliArguments_RejectsInvalidInput(string commandLine)
    {
        var input = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Throws<FormatException>(() => CliArguments.Parse(input));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("check --help")]
    [InlineData("adopt --name X -h")]
    public void CliArguments_HelpFlags_SelectHelpCommand(string commandLine)
    {
        var input = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("help", CliArguments.Parse(input).Command);
    }

    [Theory]
    [InlineData("check --name X", "name", "adopt")]
    [InlineData("adopt --fail-on warning", "fail-on", "check")]
    public void CliArguments_WrongCommandOption_Throws(string commandLine, string option, string otherCommand)
    {
        var input = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var ex = Assert.Throws<FormatException>(() => CliArguments.Parse(input));
        Assert.Contains($"--{option}", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"'{otherCommand}'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CliArguments_OptionAsValue_ReportsMissingValue()
    {
        var ex = Assert.Throws<FormatException>(() => CliArguments.Parse(["check", "--assembly", "--context", "X"]));
        Assert.Equal("Option --assembly needs a value.", ex.Message);
    }

    [Fact]
    public void CliArguments_DashValue_IsAccepted()
    {
        var args = CliArguments.Parse(["check", "--connection", "-weird"]);
        Assert.Equal("-weird", args.Get("connection"));
    }

    [Fact]
    public async Task Main_HelpFlag_ReturnsZero()
    {
        var output = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            Assert.Equal(0, await Program.Main(["--help"]));
        }
        finally
        {
            Console.SetOut(output);
        }
    }

    [Fact]
    public async Task Main_UsageError_ReturnsExitCode2()
    {
        var error = Console.Error;
        Console.SetError(TextWriter.Null);
        try
        {
            Assert.Equal(2, await Program.Main(["check", "--format", "xml", "--assembly", "missing.dll", "--context", "X"]));
            Assert.Equal(2, await Program.Main(["check", "--assembly", "/nonexistent/App.dll", "--context", "X"]));
        }
        finally
        {
            Console.SetError(error);
        }
    }

    [Fact]
    public void FindContextType_ResolvesShortAndFullNames()
    {
        var assembly = typeof(ShopDb).Assembly;

        Assert.Equal(typeof(ShopDb), ContextLoader.FindContextType(assembly, "ShopDb"));
        Assert.Equal(typeof(ShopDb), ContextLoader.FindContextType(assembly, "SqlSchemaDriftWatch.Tests.ShopDb"));
        var ex = Assert.Throws<InvalidOperationException>(() => ContextLoader.FindContextType(assembly, "Nope"));
        Assert.Contains("SqlSchemaDriftWatch.Tests.ShopDb", ex.Message, StringComparison.Ordinal);
    }
}
