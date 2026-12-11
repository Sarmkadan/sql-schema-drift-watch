namespace SqlSchemaDriftWatch.Tests;

public class IgnoreRulesTests
{
    private static DriftItem Item(DriftKind kind, string path) => new(kind, DriftSeverity.Warning, path, "m");

    [Fact]
    public void SingleStar_StaysWithinSegment()
    {
        var rule = new IgnoreRule("dbo.tmp_*");

        Assert.True(rule.Matches(Item(DriftKind.ExtraTable, "dbo.tmp_import")));
        Assert.False(rule.Matches(Item(DriftKind.ExtraTable, "sales.tmp_import")));
    }

    [Fact]
    public void TableRule_CoversColumnsAndIndexes()
    {
        var rule = new IgnoreRule("dbo.AuditLog");

        Assert.True(rule.Matches(Item(DriftKind.ExtraColumn, "dbo.AuditLog.Payload")));
        Assert.True(rule.Matches(Item(DriftKind.ExtraIndex, "dbo.AuditLog.IX_AuditLog_At")));
        Assert.False(rule.Matches(Item(DriftKind.ExtraTable, "dbo.AuditLogArchive")));
    }

    [Fact]
    public void DoubleStar_CrossesSegments_AndMatchingIsCaseInsensitive()
    {
        var rule = new IgnoreRule("**.ix_DBA_*");

        Assert.True(rule.Matches(Item(DriftKind.ExtraIndex, "public.orders.IX_dba_total")));
    }

    [Fact]
    public void KindsFilter_LimitsRule()
    {
        var rules = IgnoreRules.Parse("""
            ignore:
              - pattern: "*.*.IX_dba_*"
                kinds: [ExtraIndex]
                reason: DBA performance indexes
            """);

        Assert.True(rules.IsIgnored(Item(DriftKind.ExtraIndex, "dbo.Orders.IX_dba_total")));
        Assert.False(rules.IsIgnored(Item(DriftKind.MissingIndex, "dbo.Orders.IX_dba_total")));
    }

    [Fact]
    public void Parse_EmptyDocument_ReturnsNoRules()
    {
        Assert.Empty(IgnoreRules.Parse(string.Empty).Rules);
        Assert.Empty(IgnoreRules.Parse("other: 1").Rules);
    }

    [Theory]
    [InlineData("ignore: nope")]
    [InlineData("ignore:\n  - pattern: \"x\"\n    kinds: [NotAKind]")]
    [InlineData("ignore:\n  - kinds: [ExtraIndex]")]
    [InlineData("ignore:\n  - pattern: x\n    colour: red")]
    [InlineData("ignore: [unclosed")]
    public void Parse_InvalidFiles_ThrowFormatException(string yaml)
    {
        Assert.Throws<FormatException>(() => IgnoreRules.Parse(yaml));
    }

    [Theory]
    [InlineData("ignore:\n  - pattern: x\n    kinds: \"ExtraIndex, ExtraTable\"")]
    [InlineData("ignore:\n  - pattern: x\n    kinds: 3")]
    [InlineData("ignore:\n  - pattern: x\n    kinds: []")]
    [InlineData("ignore:\n  - pattern: x\n    kinds: {a: b}")]
    [InlineData("ignore:\n  - pattern: x\n    kinds: [[ExtraIndex]]")]
    public void Parse_InvalidKinds_ThrowFormatException(string yaml)
    {
        Assert.Throws<FormatException>(() => IgnoreRules.Parse(yaml));
    }

    [Fact]
    public void Parse_ComplexKey_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => IgnoreRules.Parse("ignore:\n  - ? [a, b]\n    : x"));
    }

    [Fact]
    public void Parse_ComplexKey_ThrowsFormatExceptionWithLine()
    {
        var ex = Assert.Throws<FormatException>(() => IgnoreRules.Parse("ignore:\n  - ? [a, b]\n    : c"));

        Assert.Contains("line 2", ex.Message);
    }

    [Fact]
    public void Parse_MultiDocumentStream_ThrowsFormatException()
    {
        var ex = Assert.Throws<FormatException>(() => IgnoreRules.Parse("ignore:\n  - x\n---\nignore:\n  - y\n"));

        Assert.Contains("single YAML document", ex.Message);
    }

    private static readonly string[] FuzzBases =
    [
        "ignore:\n  - \"dbo.__RefactorLog\"\n",
        "ignore:\n  - pattern: \"*.*.IX_dba_*\"\n    kinds: [ExtraIndex]\n    reason: DBA indexes\n",
        "ignore: []\n",
    ];

    private static string Mutate(string text, Random rnd)
    {
        const string inserts = ":-?[{&*|\t\n";
        var op = rnd.Next(3);
        if (op == 0 && text.Length > 0)
        {
            return text.Remove(rnd.Next(text.Length), 1);
        }

        if (op == 1)
        {
            return text.Insert(rnd.Next(text.Length + 1), inserts[rnd.Next(inserts.Length)].ToString());
        }

        var lines = text.Split('\n');
        var index = rnd.Next(lines.Length);
        return string.Join('\n', lines.Take(index + 1).Concat(lines.Skip(index)));
    }

    [Fact]
    public void Parse_MutatedYaml_OnlyThrowsFormatException()
    {
        for (var seed = 1; seed <= 300; seed++)
        {
            var rnd = new Random(seed);
            var text = Mutate(FuzzBases[rnd.Next(FuzzBases.Length)], rnd);

            try
            {
                IgnoreRules.Parse(text);
            }
            catch (FormatException)
            {
            }
            catch (Exception ex)
            {
                Assert.Fail($"Seed {seed}: expected FormatException but got {ex.GetType().FullName}: {ex.Message}\nMutated text:\n{text}");
            }
        }
    }

    [Fact]
    public void Parse_SingleScalarKind_IsAccepted()
    {
        var rules = IgnoreRules.Parse("""
            ignore:
              - pattern: x
                kind: extraindex
            """);

        Assert.Equal([DriftKind.ExtraIndex], Assert.Single(rules.Rules).Kinds!);
    }

    [Fact]
    public void Parse_KeepsReason()
    {
        var rules = IgnoreRules.Parse("""
            ignore:
              - pattern: x
                reason: managed by DBA
              - legacy_*
            """);

        Assert.Equal("managed by DBA", rules.Rules[0].Reason);
        Assert.Null(rules.Rules[1].Reason);
    }

    [Fact]
    public void Apply_SplitsReportedAndIgnored()
    {
        var rules = new IgnoreRules([new IgnoreRule("legacy_*")]);
        var (reported, ignored) = rules.Apply([Item(DriftKind.ExtraTable, "legacy_users"), Item(DriftKind.ExtraTable, "users_v2")]);

        Assert.Equal("users_v2", Assert.Single(reported).ObjectPath);
        Assert.Equal("legacy_users", Assert.Single(ignored).ObjectPath);
    }
}
