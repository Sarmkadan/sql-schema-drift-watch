using System.Text.Json;
using System.Text.Json.Nodes;

namespace SqlSchemaDriftWatch.Tests;

public class ReportContractTests
{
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
    public void RuleId_IsStableForShippedKinds(DriftKind kind, string expected)
    {
        // The expected ids are typed out by hand on purpose. GitHub code-scanning alert history is keyed by rule id,
        // so these must never be derived from the enum order. New kinds must be appended to DriftKind and get the
        // next SD number here; never insert or reorder entries, and never change an existing id.
        Assert.Equal(expected, DriftReportWriter.RuleId(kind));
    }

    [Fact]
    public void Sarif_RuleIndexPointsAtMatchingRule()
    {
        var result = new DriftCheckResult(
            SqlDialect.PostgreSql,
            [
                new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "public.orders.ix_a", "Extra index a."),
                new DriftItem(DriftKind.MissingTable, DriftSeverity.Error, "public.customers", "Missing table."),
                new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "public.orders.ix_b", "Extra index b."),
            ],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteSarif(result, writer);

        using var doc = JsonDocument.Parse(writer.ToString());
        var driver = doc.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver");
        var rules = driver.GetProperty("rules");
        string[] expectedRuleNames = ["MissingTable", "ExtraIndex"];
        Assert.Equal(expectedRuleNames, rules.EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToArray());

        var results = doc.RootElement.GetProperty("runs")[0].GetProperty("results");
        for (var i = 0; i < results.GetArrayLength(); i++)
        {
            var item = results[i];
            var ruleIndex = item.GetProperty("ruleIndex").GetInt32();
            Assert.Equal(item.GetProperty("ruleId").GetString(), rules[ruleIndex].GetProperty("id").GetString());
        }

        var extraA = results[0].GetProperty("partialFingerprints").GetProperty("driftObject/v1").GetString();
        var extraB = results[2].GetProperty("partialFingerprints").GetProperty("driftObject/v1").GetString();
        Assert.NotEqual(extraA, extraB);
    }

    [Fact]
    public void Sarif_InfoSeverity_IsNote()
    {
        var result = new DriftCheckResult(
            SqlDialect.Sqlite,
            [new DriftItem(DriftKind.PendingModelChanges, DriftSeverity.Info, "main.orders", "Pending changes.")],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteSarif(result, writer);

        using var doc = JsonDocument.Parse(writer.ToString());
        var item = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
        Assert.Equal("note", item.GetProperty("level").GetString());
    }

    [Fact]
    public void Json_AbsentExpectedActual_AreNull()
    {
        var result = new DriftCheckResult(
            SqlDialect.Sqlite,
            [new DriftItem(DriftKind.MissingTable, DriftSeverity.Error, "main.orders", "Missing table.")],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteJson(result, writer);

        using var doc = JsonDocument.Parse(writer.ToString());
        var item = doc.RootElement.GetProperty("items")[0];
        Assert.True(item.TryGetProperty("expected", out var expected));
        Assert.Equal(JsonValueKind.Null, expected.ValueKind);
        Assert.True(item.TryGetProperty("actual", out var actual));
        Assert.Equal(JsonValueKind.Null, actual.ValueKind);
    }

    [Fact]
    public void Json_IgnoredItemsAreListedSeparately()
    {
        var result = new DriftCheckResult(
            SqlDialect.PostgreSql,
            [
                new DriftItem(DriftKind.ExtraColumn, DriftSeverity.Error, "public.a.x", "e"),
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "public.b", "w"),
                new DriftItem(DriftKind.PendingModelChanges, DriftSeverity.Info, "public.c", "i"),
            ],
            [
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "public.dba_1", "ignored 1"),
                new DriftItem(DriftKind.ExtraIndex, DriftSeverity.Warning, "public.dba_2.ix", "ignored 2"),
            ]);
        var writer = new StringWriter();
        DriftReportWriter.WriteJson(result, writer);

        using var doc = JsonDocument.Parse(writer.ToString());
        var root = doc.RootElement;
        var summary = root.GetProperty("summary");
        var items = root.GetProperty("items");
        var ignored = root.GetProperty("ignored");

        Assert.Equal(1, summary.GetProperty("errors").GetInt32());
        Assert.Equal(1, summary.GetProperty("warnings").GetInt32());
        Assert.Equal(1, summary.GetProperty("infos").GetInt32());
        Assert.Equal(3, items.GetArrayLength());
        Assert.Equal(ignored.GetArrayLength(), summary.GetProperty("ignored").GetInt32());
        Assert.Equal(2, ignored.GetArrayLength());
        Assert.Equal("public.dba_2.ix", ignored[1].GetProperty("object").GetString());
        Assert.DoesNotContain(items.EnumerateArray(), i => i.GetProperty("object").GetString()!.StartsWith("public.dba_", StringComparison.Ordinal));
    }

    [Fact]
    public void Table_SortsByPathCaseInsensitivelyWithinSeverity()
    {
        var result = new DriftCheckResult(
            SqlDialect.SqlServer,
            [
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "dbo.b", "first"),
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "dbo.A", "second"),
                new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, "dbo.c", "third"),
            ],
            []);
        var writer = new StringWriter();
        DriftReportWriter.WriteTable(result, writer);
        var lines = writer.ToString().Split('\n');

        Assert.Contains("dbo.A", lines[2], StringComparison.Ordinal);
        Assert.Contains("dbo.b", lines[3], StringComparison.Ordinal);
        Assert.Contains("dbo.c", lines[4], StringComparison.Ordinal);
    }
}
