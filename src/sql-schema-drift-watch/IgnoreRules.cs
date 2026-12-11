using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Glob rules for objects owned by DBAs or other tooling. Loaded from YAML:
/// <code>
/// ignore:
///   - "dbo.__RefactorLog"            # whole table, including its columns and indexes
///   - pattern: "*.*.IX_dba_*"        # any DBA index on any table
///     kinds: [ExtraIndex]
/// </code>
/// <c>*</c> matches within one path segment, <c>**</c> matches across segments, <c>?</c> matches one character.
/// </summary>
public sealed class IgnoreRules
{
    public IgnoreRules(IEnumerable<IgnoreRule> rules)
    {
        Rules = rules.ToList();
    }

    public static IgnoreRules Empty { get; } = new([]);

    public IReadOnlyList<IgnoreRule> Rules { get; }

    public static IgnoreRules Load(string path) => Parse(File.ReadAllText(path));

    public static IgnoreRules Parse(string yaml)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            throw new FormatException($"Ignore file is not valid YAML: {ex.Message}", ex);
        }
        catch (InvalidOperationException ex)
        {
            // YamlDotNet's scanner can fail its own state checks on some malformed flow collections.
            throw new FormatException("Ignore file is not valid YAML.", ex);
        }

        if (stream.Documents.Count > 1)
        {
            throw new FormatException("Ignore file must contain a single YAML document.");
        }

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is YamlScalarNode { Value: null or "" })
        {
            return Empty;
        }

        if (stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new FormatException("Ignore file must be a mapping with an 'ignore' list.");
        }

        if (!root.Children.TryGetValue(new YamlScalarNode("ignore"), out var listNode))
        {
            return Empty;
        }

        if (listNode is not YamlSequenceNode list)
        {
            throw new FormatException("'ignore' must be a list.");
        }

        var rules = new List<IgnoreRule>();
        foreach (var entry in list)
        {
            switch (entry)
            {
                case YamlScalarNode scalar when !string.IsNullOrWhiteSpace(scalar.Value):
                    rules.Add(new IgnoreRule(scalar.Value));
                    break;
                case YamlMappingNode map:
                    rules.Add(ParseRule(map));
                    break;
                default:
                    throw new FormatException($"Unsupported ignore entry at line {entry.Start.Line}.");
            }
        }

        return new IgnoreRules(rules);
    }

    public bool IsIgnored(DriftItem item) => Rules.Any(r => r.Matches(item));

    /// <summary>
    /// Splits items into reported and ignored lists.
    /// </summary>
    public (IReadOnlyList<DriftItem> Reported, IReadOnlyList<DriftItem> Ignored) Apply(IEnumerable<DriftItem> items)
    {
        var reported = new List<DriftItem>();
        var ignored = new List<DriftItem>();
        foreach (var item in items)
        {
            (IsIgnored(item) ? ignored : reported).Add(item);
        }

        return (reported, ignored);
    }

    private static IgnoreRule ParseRule(YamlMappingNode map)
    {
        string? pattern = null;
        string? reason = null;
        HashSet<DriftKind>? kinds = null;
        foreach (var (keyNode, valueNode) in map.Children)
        {
            if (keyNode is not YamlScalarNode { Value: { } key })
            {
                throw new FormatException($"Ignore rule keys must be plain strings (line {keyNode.Start.Line}).");
            }

            switch (key)
            {
                case "pattern":
                case "object":
                    pattern = (valueNode as YamlScalarNode)?.Value;
                    break;
                case "kinds":
                case "kind":
                    kinds = ParseKinds(valueNode);
                    break;
                case "reason":
                    reason = (valueNode as YamlScalarNode)?.Value;
                    break;
                default:
                    throw new FormatException($"Unknown ignore rule key '{key}' at line {keyNode.Start.Line}.");
            }
        }

        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw new FormatException($"Ignore rule at line {map.Start.Line} has no 'pattern'.");
        }

        return new IgnoreRule(pattern, kinds) { Reason = reason };
    }

    private static HashSet<DriftKind> ParseKinds(YamlNode node)
    {
        IList<YamlNode> nodes = node is YamlSequenceNode seq ? seq.Children : [node];
        if (nodes.Count == 0 || nodes.Any(n => n is not YamlScalarNode))
        {
            throw new FormatException($"'kinds' at line {node.Start.Line} must be a kind name or a non-empty list of kind names.");
        }

        var kinds = new HashSet<DriftKind>();
        foreach (var value in nodes.Cast<YamlScalarNode>())
        {
            var name = Enum.GetNames<DriftKind>().FirstOrDefault(n => string.Equals(n, value.Value, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                throw new FormatException($"Unknown drift kind '{value.Value}' at line {value.Start.Line}.");
            }

            kinds.Add(Enum.Parse<DriftKind>(name));
        }

        return kinds;
    }
}

/// <summary>
/// A single glob rule, optionally restricted to some drift kinds. A rule that matches a table path
/// also matches every column and index path below it.
/// </summary>
public sealed class IgnoreRule
{
    private readonly Regex _regex;

    public IgnoreRule(string pattern, IReadOnlySet<DriftKind>? kinds = null)
    {
        Pattern = pattern;
        Kinds = kinds is { Count: > 0 } ? kinds : null;
        _regex = new Regex(GlobToRegex(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public string Pattern { get; }

    public IReadOnlySet<DriftKind>? Kinds { get; }

    /// <summary>
    /// Free-text note from the ignore file. Informational only; it does not affect matching.
    /// </summary>
    public string? Reason { get; init; }

    public bool Matches(DriftItem item)
    {
        if (Kinds is not null && !Kinds.Contains(item.Kind))
        {
            return false;
        }

        var path = item.ObjectPath;
        while (true)
        {
            if (_regex.IsMatch(path))
            {
                return true;
            }

            var dot = path.LastIndexOf('.');
            if (dot <= 0)
            {
                return false;
            }

            path = path[..dot];
        }
    }

    private static string GlobToRegex(string glob)
    {
        var sb = new StringBuilder(@"\A");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                sb.Append(".*");
                i++;
            }
            else if (c == '*')
            {
                sb.Append("[^.]*");
            }
            else if (c == '?')
            {
                sb.Append("[^.]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        return sb.Append(@"\z").ToString();
    }
}
