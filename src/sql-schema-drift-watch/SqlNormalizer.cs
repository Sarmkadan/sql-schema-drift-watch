using System.Text;
using System.Text.RegularExpressions;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Normalizes store types and default expressions so that equivalent spellings compare equal,
/// for example <c>int4</c> and <c>integer</c>, or SQL Server's <c>((0))</c> and EF Core's <c>0</c>.
/// </summary>
public static partial class SqlNormalizer
{
    private static readonly Dictionary<string, string> _postgresAliases = new(StringComparer.Ordinal)
    {
        ["int"] = "integer",
        ["int4"] = "integer",
        ["serial"] = "integer",
        ["int8"] = "bigint",
        ["bigserial"] = "bigint",
        ["int2"] = "smallint",
        ["bool"] = "boolean",
        ["varchar"] = "character varying",
        ["char"] = "character",
        ["bpchar"] = "character",
        ["decimal"] = "numeric",
        ["float8"] = "double precision",
        ["float4"] = "real",
    };

    private static readonly Dictionary<string, string> _postgresTimeBases = new(StringComparer.Ordinal)
    {
        ["timestamp"] = "timestamp",
        ["timestamptz"] = "timestamp",
        ["time"] = "time",
        ["timetz"] = "time",
    };

    private static readonly Dictionary<string, string> _sqlServerAliases = new(StringComparer.Ordinal)
    {
        ["integer"] = "int",
        ["numeric"] = "decimal",
        ["rowversion"] = "timestamp",
        ["double precision"] = "float",
        ["character varying"] = "varchar",
        ["national character varying"] = "nvarchar",
    };

    /// <summary>
    /// Returns a canonical lower-case spelling of a store type for the given dialect.
    /// </summary>
    public static string NormalizeType(SqlDialect dialect, string storeType)
    {
        var text = WhitespaceRegex().Replace(storeType.Trim().ToLowerInvariant(), " ");
        text = SpaceAroundPunctuationRegex().Replace(text, "$1");
        if (dialect == SqlDialect.PostgreSql)
        {
            text = PostgresPublicSchemaRegex().Replace(text, string.Empty);
            text = PostgresQuotedIdentifierRegex().Replace(text, "$1");
        }

        var match = TypeShapeRegex().Match(text);
        if (!match.Success)
        {
            return text;
        }

        var baseName = match.Groups["base"].Value.Trim();
        var args = match.Groups["args"].Value;
        var suffix = match.Groups["suffix"].Value;

        switch (dialect)
        {
            case SqlDialect.PostgreSql:
                if (baseName.EndsWith("[]", StringComparison.Ordinal))
                {
                    suffix = "[]" + suffix;
                    baseName = baseName[..^2];
                }

                if (_postgresTimeBases.TryGetValue(baseName, out var pgTimeBase))
                {
                    // The time zone clause sits in the suffix (the lazy base group never absorbs it),
                    // so the alias is chosen from the base and the clause, keeping precision in args.
                    var zone = PostgresTimeZoneRegex().Match(suffix);
                    var withZone = zone.Success ? zone.Groups["zone"].Value == "with" : baseName is "timestamptz" or "timetz";
                    suffix = (withZone ? " with time zone" : " without time zone") + suffix[zone.Length..];
                    baseName = pgTimeBase;
                }
                else if (_postgresAliases.TryGetValue(baseName, out var pgAlias))
                {
                    baseName = pgAlias;
                }

                break;
            case SqlDialect.SqlServer:
                if (_sqlServerAliases.TryGetValue(baseName, out var msAlias))
                {
                    baseName = msAlias;
                }

                if (baseName == "decimal" && args.Length == 0)
                {
                    args = "(18,0)";
                }

                if (baseName is "datetime2" or "datetimeoffset" or "time" && args == "(7)")
                {
                    args = string.Empty;
                }

                break;
            case SqlDialect.Sqlite:
            default:
                break;
        }

        return baseName + args + suffix;
    }

    /// <summary>
    /// Returns a canonical spelling of a default expression, or <c>null</c> when there is no default.
    /// String literals keep their case; everything else is lower-cased.
    /// </summary>
    public static string? NormalizeDefault(SqlDialect dialect, string? defaultSql)
    {
        if (string.IsNullOrWhiteSpace(defaultSql))
        {
            return null;
        }

        var text = defaultSql.Trim();
        string previous;
        do
        {
            previous = text;
            text = StripOuterParentheses(text);
            if (dialect == SqlDialect.PostgreSql)
            {
                text = PostgresCastRegex().Replace(text, string.Empty).Trim();
            }

            var cast = CastRegex().Match(text);
            if (cast.Success)
            {
                text = cast.Groups["inner"].Value.Trim();
            }

            if (dialect == SqlDialect.SqlServer)
            {
                var convert = ConvertRegex().Match(text);
                if (convert.Success)
                {
                    text = convert.Groups["inner"].Value.Trim();
                }
            }

            if (dialect == SqlDialect.SqlServer && text.StartsWith("N'", StringComparison.OrdinalIgnoreCase))
            {
                text = text[1..];
            }
        }
        while (text != previous);

        if (text.Length == 0 || string.Equals(text, "null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return NormalizeOutsideLiterals(text);
    }

    /// <summary>
    /// Lower-cases and collapses whitespace outside single-quoted literals. A doubled quote toggles the literal state twice,
    /// so it is copied through unchanged.
    /// </summary>
    private static string NormalizeOutsideLiterals(string text)
    {
        var builder = new StringBuilder(text.Length);
        var inString = false;
        var lastWasSpace = false;
        foreach (var c in text)
        {
            if (c == '\'')
            {
                inString = !inString;
                builder.Append(c);
                lastWasSpace = false;
            }
            else if (inString)
            {
                builder.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                }

                lastWasSpace = true;
            }
            else
            {
                builder.Append(char.ToLowerInvariant(c));
                lastWasSpace = false;
            }
        }

        return builder.ToString();
    }

    private static string StripOuterParentheses(string text)
    {
        while (text.Length >= 2 && text[0] == '(' && text[^1] == ')' && ClosesAtEnd(text))
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    private static bool ClosesAtEnd(string text)
    {
        var depth = 0;
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\'')
            {
                inString = !inString;
            }
            else if (!inString && c == '(')
            {
                depth++;
            }
            else if (!inString && c == ')')
            {
                depth--;
                if (depth == 0 && i != text.Length - 1)
                {
                    return false;
                }
            }
        }

        return depth == 0;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\s*([(),])\s*")]
    private static partial Regex SpaceAroundPunctuationRegex();

    [GeneratedRegex(@"^(?<base>[a-z_][a-z0-9_ ]*?(\[\])?)(?<args>\([^)]*\))?(?<suffix>( ?with(out)? time zone)?(\[\])*)$")]
    private static partial Regex TypeShapeRegex();

    [GeneratedRegex(@"^(?:""public""|public)\.")]
    private static partial Regex PostgresPublicSchemaRegex();

    [GeneratedRegex(@"""([a-z_][a-z0-9_ ]*)""")]
    private static partial Regex PostgresQuotedIdentifierRegex();

    [GeneratedRegex(@"^ ?(?<zone>with(?:out)?) time zone")]
    private static partial Regex PostgresTimeZoneRegex();

    [GeneratedRegex(@"::[a-z_][a-z0-9_ ]*(\(\d+(,\s*\d+)?\))?(\[\])?$", RegexOptions.IgnoreCase)]
    private static partial Regex PostgresCastRegex();

    [GeneratedRegex(@"^cast\((?<inner>.+)\s+as\s+[a-z0-9_ ]+(\([^)]*\))?\)$", RegexOptions.IgnoreCase)]
    private static partial Regex CastRegex();

    [GeneratedRegex(@"^convert\(\[?[a-z0-9_ ]+\]?(\([^)]*\))?,(?<inner>[^,]+)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex ConvertRegex();
}
