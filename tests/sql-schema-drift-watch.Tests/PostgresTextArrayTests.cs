namespace SqlSchemaDriftWatch.Tests;

public class PostgresTextArrayTests
{
    private const string Alphabet = "abcXYZ _,\"\\{}";

    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 200).Select(seed => new object[] { seed });

    [Theory]
    [InlineData("{a,b}", "a|b")]
    [InlineData("{}", "")]
    [InlineData("{\"Order Id\",total}", "Order Id|total")]
    [InlineData("{\"a,b\"}", "a,b")]
    [InlineData("{\"say \\\"hi\\\"\"}", "say \"hi\"")]
    [InlineData("{\"back\\\\slash\"}", "back\\slash")]
    [InlineData("{ x , y }", "x|y")]
    [InlineData("{NULL,x}", "x")]
    public void ParseTextArray_HandlesQuotingRules(string input, string expectedJoined)
    {
        // '|' separates expected elements; the empty string stands for an empty array.
        var expected = expectedJoined.Length == 0 ? Array.Empty<string>() : expectedJoined.Split('|');
        Assert.Equal(expected, PostgresSchemaReader.ParseTextArray(input));
    }

    [Fact]
    public void ParseTextArray_UnterminatedQuote_Throws() =>
        Assert.Throws<FormatException>(() => PostgresSchemaReader.ParseTextArray("{\"Order Id,total}"));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void ParseTextArray_RoundTripsQuotedNames(int seed)
    {
        var random = new Random(seed);
        var names = Enumerable.Range(0, random.Next(0, 6))
            .Select(_ => RandomName(random))
            .ToList();

        var literal = SerializeArray(names, random);
        var parsed = PostgresSchemaReader.ParseTextArray(literal);

        Assert.True(names.SequenceEqual(parsed), $"seed={seed}, literal={literal}, expected=[{string.Join("|", names)}], actual=[{string.Join("|", parsed)}]");
    }

    private static string RandomName(Random random)
    {
        var length = random.Next(1, 9);
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Alphabet[random.Next(Alphabet.Length)];
        }

        return new string(chars);
    }

    // Mirrors PostgreSQL array output: quotes always, or only when the element would otherwise be ambiguous.
    private static string SerializeArray(IReadOnlyList<string> names, Random random)
    {
        var elements = names.Select(name => random.Next(2) == 0 || NeedsQuotes(name) ? Quote(name) : name);
        return "{" + string.Join(",", elements) + "}";
    }

    private static bool NeedsQuotes(string name) =>
        name.Length == 0 || name.Equals("NULL", StringComparison.OrdinalIgnoreCase) || name.Any(c => char.IsWhiteSpace(c) || c is ',' or '"' or '\\' or '{' or '}');

    private static string Quote(string name) =>
        "\"" + name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
