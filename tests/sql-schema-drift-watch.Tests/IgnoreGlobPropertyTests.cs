using System.Text;

namespace SqlSchemaDriftWatch.Tests;

public class IgnoreGlobPropertyTests
{
    private const int SeedCount = 200;

    private const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_";

    // Characters that real object names contain and that are special to regular expressions.
    private const string Metacharacters = "$#+()[]{}^|\\ ";

    private const string NonAscii = "éЖñΩ";

    private const string SegmentChars = Letters + Metacharacters + NonAscii;

    private const string PatternChars = "*?." + SegmentChars;

    private static DriftItem Item(string path) => new(DriftKind.ExtraIndex, DriftSeverity.Warning, path, "m");

    private static string Message(int seed, string pattern, string path) =>
        $"seed {seed}: pattern '{pattern}' vs path '{path}'";

    private static void ForEachSeed(Action<int, Random> body)
    {
        for (var seed = 1; seed <= SeedCount; seed++)
        {
            body(seed, new Random(seed));
        }
    }

    private static string RandomSegment(Random rnd)
    {
        var length = rnd.Next(1, 13);
        var sb = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            sb.Append(SegmentChars[rnd.Next(SegmentChars.Length)]);
        }

        return sb.ToString();
    }

    private static string[] RandomSegments(Random rnd)
    {
        var count = rnd.Next(1, 4);
        return Enumerable.Range(0, count).Select(_ => RandomSegment(rnd)).ToArray();
    }

    private static bool SameIgnoringCase(char a, char b) =>
        char.ToUpperInvariant(a) == char.ToUpperInvariant(b) || char.ToLowerInvariant(a) == char.ToLowerInvariant(b);

    [Fact]
    public void Literal_MatchesItselfAndCaseVariants()
    {
        ForEachSeed((seed, rnd) =>
        {
            var path = string.Join('.', RandomSegments(rnd));
            var rule = new IgnoreRule(path);

            Assert.True(rule.Matches(Item(path)), Message(seed, path, path));

            var upper = path.ToUpperInvariant();
            Assert.True(rule.Matches(Item(upper)), Message(seed, path, upper));
        });
    }

    [Fact]
    public void Literal_DoesNotMatchDifferentSiblings()
    {
        ForEachSeed((seed, rnd) =>
        {
            var segment = RandomSegment(rnd);
            var index = rnd.Next(segment.Length);
            char replacement;
            do
            {
                replacement = SegmentChars[rnd.Next(SegmentChars.Length)];
            }
            while (SameIgnoringCase(replacement, segment[index]));

            var chars = segment.ToCharArray();
            chars[index] = replacement;
            var sibling = new string(chars);

            Assert.False(new IgnoreRule(segment).Matches(Item(sibling)), Message(seed, segment, sibling));
        });
    }

    [Fact]
    public void ParentPattern_MatchesChildren()
    {
        ForEachSeed((seed, rnd) =>
        {
            var segments = RandomSegments(rnd);
            var path = string.Join('.', segments);

            for (var k = 1; k <= segments.Length; k++)
            {
                var pattern = string.Join('.', segments.Take(k));
                Assert.True(new IgnoreRule(pattern).Matches(Item(path)), Message(seed, pattern, path));
            }
        });
    }

    [Fact]
    public void ChildPattern_DoesNotMatchParent()
    {
        ForEachSeed((seed, rnd) =>
        {
            var segments = Enumerable.Range(0, 3).Select(_ => RandomSegment(rnd)).ToArray();
            var pattern = string.Join('.', segments);
            var parent = string.Join('.', segments.Take(2));

            Assert.False(new IgnoreRule(pattern).Matches(Item(parent)), Message(seed, pattern, parent));
        });
    }

    [Fact]
    public void SingleStar_ReplacesExactlyOneSegment()
    {
        ForEachSeed((seed, rnd) =>
        {
            var segments = RandomSegments(rnd);
            var path = string.Join('.', segments);

            string[] patternSegments = [.. segments];
            patternSegments[rnd.Next(segments.Length)] = "*";
            var pattern = string.Join('.', patternSegments);

            Assert.True(new IgnoreRule(pattern).Matches(Item(path)), Message(seed, pattern, path));
        });
    }

    [Fact]
    public void SingleStar_WithSuffix_MatchesOnlySegmentsEndingWithSuffix()
    {
        ForEachSeed((seed, rnd) =>
        {
            var suffix = RandomSegment(rnd);
            var pattern = "*" + suffix;
            var single = rnd.Next(2) == 0 ? RandomSegment(rnd) + suffix : RandomSegment(rnd);

            var expected = single.ToUpperInvariant().EndsWith(suffix.ToUpperInvariant(), StringComparison.Ordinal);

            Assert.Equal(expected, new IgnoreRule(pattern).Matches(Item(single)));
        });
    }

    [Fact]
    public void QuestionMark_MatchesExactlyOneCharacter()
    {
        ForEachSeed((seed, rnd) =>
        {
            var segments = RandomSegments(rnd);
            var index = rnd.Next(segments.Length);
            var segment = segments[index];
            var charIndex = rnd.Next(segment.Length);

            string[] patternSegments = [.. segments];
            patternSegments[index] = segment[..charIndex] + "?" + segment[(charIndex + 1)..];
            var pattern = string.Join('.', patternSegments);
            var path = string.Join('.', segments);

            Assert.True(new IgnoreRule(pattern).Matches(Item(path)), Message(seed, pattern, path));

            var single = RandomSegment(rnd);
            var extra = single + "?";
            Assert.False(new IgnoreRule(extra).Matches(Item(single)), Message(seed, extra, single));
        });
    }

    [Fact]
    public void DoubleStar_MatchesAnything()
    {
        ForEachSeed((seed, rnd) =>
        {
            var path = string.Join('.', RandomSegments(rnd));

            Assert.True(new IgnoreRule("**").Matches(Item(path)), Message(seed, "**", path));

            var prefix = path[..rnd.Next(1, path.Length + 1)];
            var pattern = prefix + "**";
            var upper = path.ToUpperInvariant();

            Assert.True(new IgnoreRule(pattern).Matches(Item(upper)), Message(seed, pattern, upper));
        });
    }

    [Fact]
    public void RandomPatterns_NeverThrow()
    {
        ForEachSeed((seed, rnd) =>
        {
            var pattern = new string(Enumerable.Range(0, rnd.Next(0, 201))
                .Select(_ => PatternChars[rnd.Next(PatternChars.Length)])
                .ToArray());
            var path = string.Join('.', RandomSegments(rnd));

            try
            {
                new IgnoreRule(pattern).Matches(Item(path));
            }
            catch (Exception ex)
            {
                Assert.Fail($"{Message(seed, pattern, path)} threw {ex.GetType().FullName}: {ex.Message}");
            }
        });
    }

    [Fact]
    public void TrailingNewline_IsNotIgnoredByExactPattern()
    {
        Assert.False(new IgnoreRule("dbo.orders").Matches(Item("dbo.orders\n")));
    }
}
