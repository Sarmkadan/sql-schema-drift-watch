using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SqlSchemaDriftWatch.Tests;

public class SqlNormalizerInvariantTests
{
    private const int SeedCount = 300;
    private const int RandomStringCount = 200;
    private const string LiteralAlphabet = "abAB ()";

    private static readonly SqlDialect[] Dialects = [SqlDialect.Sqlite, SqlDialect.PostgreSql, SqlDialect.SqlServer];

    private static readonly string[] PostgresCastSuffixes = ["::text", "::character varying", "::numeric(18,2)", "::text[]"];

    private static readonly string[] CastTypes = ["text", "character varying", "numeric(18,2)", "int"];

    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, SeedCount).Select(seed => new object[] { seed });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void NeverThrows(int seed)
    {
        var random = new Random(seed);
        foreach (var dialect in Dialects)
        {
            var inputs = new List<string> { GenerateExpression(random, dialect) };
            for (var i = 0; i < RandomStringCount; i++)
            {
                inputs.Add(RandomPrintable(random));
            }

            foreach (var input in inputs)
            {
                var exception = Record.Exception(() => SqlNormalizer.NormalizeDefault(dialect, input));
                Assert.True(exception is null, $"seed {seed}, dialect {dialect}, input '{input}' threw {exception}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void IsIdempotent(int seed)
    {
        var random = new Random(seed);
        foreach (var dialect in Dialects)
        {
            var inputs = new List<string> { GenerateExpression(random, dialect) };
            for (var i = 0; i < RandomStringCount; i++)
            {
                inputs.Add(RandomPrintable(random));
            }

            foreach (var input in inputs)
            {
                var once = SqlNormalizer.NormalizeDefault(dialect, input);
                if (once is null)
                {
                    continue;
                }

                var twice = SqlNormalizer.NormalizeDefault(dialect, once);
                Assert.True(once == twice, $"seed {seed}, dialect {dialect}, input '{input}': once '{once}', twice '{twice}'");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void OuterParenthesesAreInsignificant(int seed)
    {
        var random = new Random(seed);
        foreach (var dialect in Dialects)
        {
            var x = GenerateExpression(random, dialect);
            var expected = SqlNormalizer.NormalizeDefault(dialect, x);
            foreach (var wrapped in new[] { "(" + x + ")", "((" + x + "))" })
            {
                var actual = SqlNormalizer.NormalizeDefault(dialect, wrapped);
                Assert.True(expected == actual, $"seed {seed}, dialect {dialect}, input '{wrapped}': expected '{expected}' for '{x}', got '{actual}'");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void SurroundingWhitespaceIsInsignificant(int seed)
    {
        var random = new Random(seed);
        foreach (var dialect in Dialects)
        {
            var x = GenerateExpression(random, dialect);
            var padded = "  " + x + "\t";
            var expected = SqlNormalizer.NormalizeDefault(dialect, x);
            var actual = SqlNormalizer.NormalizeDefault(dialect, padded);
            Assert.True(expected == actual, $"seed {seed}, dialect {dialect}, input '{padded}': expected '{expected}' for '{x}', got '{actual}'");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void PostgresCastSuffixIsInsignificant(int seed)
    {
        var random = new Random(seed);
        var x = GenerateLiteral(random, allowNPrefix: false);
        var suffixed = x + "::text";
        var expected = SqlNormalizer.NormalizeDefault(SqlDialect.PostgreSql, x);
        var actual = SqlNormalizer.NormalizeDefault(SqlDialect.PostgreSql, suffixed);
        Assert.True(expected == actual, $"seed {seed}, input '{suffixed}': expected '{expected}' for '{x}', got '{actual}'");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void SqlServerNPrefixIsInsignificant(int seed)
    {
        var random = new Random(seed);
        var body = StringBody(random);
        var plain = "'" + body + "'";
        var prefixed = "N" + plain;
        var expected = SqlNormalizer.NormalizeDefault(SqlDialect.SqlServer, plain);
        var actual = SqlNormalizer.NormalizeDefault(SqlDialect.SqlServer, prefixed);
        Assert.True(expected == actual, $"seed {seed}, input '{prefixed}': expected '{expected}' for '{plain}', got '{actual}'");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n ")]
    public void WhitespaceOnly_IsNull(string input)
    {
        foreach (var dialect in Dialects)
        {
            Assert.Null(SqlNormalizer.NormalizeDefault(dialect, input));
        }
    }

    [Fact]
    public void DeepNesting_Completes()
    {
        const int depth = 2000;
        var input = new string('(', depth) + "0" + new string(')', depth);

        var stopwatch = Stopwatch.StartNew();
        var result = SqlNormalizer.NormalizeDefault(SqlDialect.SqlServer, input);
        stopwatch.Stop();

        Assert.Equal("0", result);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"nested input of depth {depth} took {stopwatch.Elapsed}");
    }

    [Theory]
    [InlineData(SqlDialect.Sqlite)]
    [InlineData(SqlDialect.PostgreSql)]
    [InlineData(SqlDialect.SqlServer)]
    public void StringLiteralsInsideExpressions_KeepTheirCase(SqlDialect dialect)
    {
        Assert.Equal("coalesce('A', 'b')", SqlNormalizer.NormalizeDefault(dialect, "COALESCE('A', 'b')"));
        Assert.NotEqual(
            SqlNormalizer.NormalizeDefault(dialect, "COALESCE('a', 'b')"),
            SqlNormalizer.NormalizeDefault(dialect, "COALESCE('A', 'b')"));
    }

    [Theory]
    [InlineData(SqlDialect.Sqlite)]
    [InlineData(SqlDialect.PostgreSql)]
    [InlineData(SqlDialect.SqlServer)]
    public void KeywordsOutsideLiterals_AreLowerCased(SqlDialect dialect)
    {
        Assert.Equal("getdate()", SqlNormalizer.NormalizeDefault(dialect, "GETDATE()"));
    }

    // Builds a balanced expression from literals, function calls, parentheses, casts and an optional N prefix.
    private static string GenerateExpression(Random random, SqlDialect dialect)
    {
        var expression = GenerateCore(random, depth: 2, dialect);

        var wraps = random.Next(4);
        for (var i = 0; i < wraps; i++)
        {
            expression = "(" + expression + ")";
        }

        if (dialect == SqlDialect.PostgreSql && random.Next(2) == 0)
        {
            expression += PostgresCastSuffixes[random.Next(PostgresCastSuffixes.Length)];
        }
        else if (random.Next(3) == 0)
        {
            expression = "CAST(" + expression + " AS " + CastTypes[random.Next(CastTypes.Length)] + ")";
        }

        return expression;
    }

    private static string GenerateCore(Random random, int depth, SqlDialect dialect)
    {
        if (depth == 0 || random.Next(3) == 0)
        {
            return GenerateLiteral(random, allowNPrefix: dialect == SqlDialect.SqlServer);
        }

        switch (random.Next(4))
        {
            case 0:
                return random.Next(2) == 0 ? "now()" : "getdate()";
            case 1:
                return "lower(" + GenerateCore(random, depth - 1, dialect) + ")";
            default:
                return "coalesce(" + GenerateCore(random, depth - 1, dialect) + ", " + GenerateCore(random, depth - 1, dialect) + ")";
        }
    }

    private static string GenerateLiteral(Random random, bool allowNPrefix)
    {
        switch (random.Next(4))
        {
            case 0:
                return random.Next(1000).ToString(CultureInfo.InvariantCulture);
            case 1:
                return random.Next(100).ToString(CultureInfo.InvariantCulture) + "." + random.Next(100).ToString("00", CultureInfo.InvariantCulture);
            default:
                var prefix = allowNPrefix && random.Next(3) == 0 ? "N" : string.Empty;
                return prefix + "'" + StringBody(random) + "'";
        }
    }

    // Body of a single-quoted literal: upper and lower case, spaces, parentheses and doubled quotes.
    private static string StringBody(Random random)
    {
        var builder = new StringBuilder();
        var length = random.Next(0, 9);
        for (var i = 0; i < length; i++)
        {
            var c = random.Next(LiteralAlphabet.Length + 1);
            if (c == LiteralAlphabet.Length)
            {
                builder.Append("''");
            }
            else
            {
                builder.Append(LiteralAlphabet[c]);
            }
        }

        return builder.ToString();
    }

    private static string RandomPrintable(Random random)
    {
        var builder = new StringBuilder();
        var length = random.Next(0, 30);
        for (var i = 0; i < length; i++)
        {
            builder.Append((char)random.Next(' ', '~' + 1));
        }

        return builder.ToString();
    }
}
