using System.Text.Json;
using System.Text.Json.Nodes;

namespace SqlSchemaDriftWatch;

public enum ReportFormat
{
    Table,
    Json,
    Sarif,
}

/// <summary>
/// Renders drift results as a console table, plain JSON or SARIF 2.1.0 for code-scanning dashboards.
/// </summary>
public static class DriftReportWriter
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    public static ReportFormat ParseFormat(string value) => value.ToLowerInvariant() switch
    {
        "table" or "text" => ReportFormat.Table,
        "json" => ReportFormat.Json,
        "sarif" => ReportFormat.Sarif,
        _ => throw new FormatException($"Unknown format '{value}'. Use table, json or sarif."),
    };

    public static void Write(DriftCheckResult result, ReportFormat format, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(writer);
        switch (format)
        {
            case ReportFormat.Json:
                WriteJson(result, writer);
                break;
            case ReportFormat.Sarif:
                WriteSarif(result, writer);
                break;
            default:
                WriteTable(result, writer);
                break;
        }
    }

    public static void WriteTable(DriftCheckResult result, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(writer);
        if (result.Items.Count == 0)
        {
            writer.WriteLine($"No schema drift found ({result.Ignored.Count} ignored).");
            return;
        }

        var headers = new[] { "SEVERITY", "KIND", "OBJECT", "DETAILS" };
        var rows = result.Items
            .OrderByDescending(i => i.Severity)
            .ThenBy(i => i.ObjectPath, StringComparer.OrdinalIgnoreCase)
            .Select(i => new[] { i.Severity.ToString().ToLowerInvariant(), i.Kind.ToString(), Escape(i.ObjectPath), Escape(i.Message) })
            .ToList();

        var widths = new int[3];
        for (var c = 0; c < 3; c++)
        {
            widths[c] = Math.Max(headers[c].Length, rows.Max(r => r[c].Length));
        }

        void Line(string[] cells) =>
            writer.WriteLine($"{cells[0].PadRight(widths[0])}  {cells[1].PadRight(widths[1])}  {cells[2].PadRight(widths[2])}  {cells[3]}");

        Line(headers);
        Line([new string('-', widths[0]), new string('-', widths[1]), new string('-', widths[2]), "-------"]);
        foreach (var row in rows)
        {
            Line(row);
        }

        var errors = result.Items.Count(i => i.Severity == DriftSeverity.Error);
        var warnings = result.Items.Count(i => i.Severity == DriftSeverity.Warning);
        var infos = result.Items.Count(i => i.Severity == DriftSeverity.Info);
        var infoPart = infos > 0 ? $", {infos} info(s)" : string.Empty;
        writer.WriteLine();
        writer.WriteLine($"{result.Items.Count} drift item(s): {errors} error(s), {warnings} warning(s){infoPart}, {result.Ignored.Count} ignored.");
    }

    public static void WriteJson(DriftCheckResult result, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(writer);
        var root = new JsonObject
        {
            ["dialect"] = result.Dialect.ToString(),
            ["summary"] = new JsonObject
            {
                ["errors"] = result.Items.Count(i => i.Severity == DriftSeverity.Error),
                ["warnings"] = result.Items.Count(i => i.Severity == DriftSeverity.Warning),
                ["infos"] = result.Items.Count(i => i.Severity == DriftSeverity.Info),
                ["ignored"] = result.Ignored.Count,
            },
            ["items"] = new JsonArray(result.Items.Select(ItemJson).ToArray<JsonNode?>()),
            ["ignored"] = new JsonArray(result.Ignored.Select(ItemJson).ToArray<JsonNode?>()),
        };
        writer.WriteLine(root.ToJsonString(_indented));
    }

    public static void WriteSarif(DriftCheckResult result, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(writer);
        var kinds = result.Items.Select(i => i.Kind).Distinct().OrderBy(k => k).ToList();
        var rules = new JsonArray(kinds.Select(k => (JsonNode?)new JsonObject
        {
            ["id"] = RuleId(k),
            ["name"] = k.ToString(),
            ["shortDescription"] = new JsonObject { ["text"] = Describe(k) },
        }).ToArray());

        var results = new JsonArray(result.Items.Select(i => (JsonNode?)new JsonObject
        {
            ["ruleId"] = RuleId(i.Kind),
            ["ruleIndex"] = kinds.IndexOf(i.Kind),
            ["level"] = i.Severity switch
            {
                DriftSeverity.Error => "error",
                DriftSeverity.Warning => "warning",
                _ => "note",
            },
            ["message"] = new JsonObject { ["text"] = i.Message },
            ["locations"] = new JsonArray(new JsonObject
            {
                ["logicalLocations"] = new JsonArray(new JsonObject
                {
                    ["fullyQualifiedName"] = i.ObjectPath,
                    ["kind"] = "object",
                }),
            }),
            ["partialFingerprints"] = new JsonObject { ["driftObject/v1"] = $"{i.Kind}:{i.ObjectPath}" },
        }).ToArray());

        var sarif = new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    ["driver"] = new JsonObject
                    {
                        ["name"] = "schema-drift",
                        ["informationUri"] = "https://github.com/Sarmkadan/sql-schema-drift-watch",
                        ["version"] = typeof(DriftReportWriter).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
                        ["rules"] = rules,
                    },
                },
                ["results"] = results,
            }),
        };
        writer.WriteLine(sarif.ToJsonString(_indented));
    }

    public static string RuleId(DriftKind kind) => "SD" + ((int)kind + 1).ToString("000", System.Globalization.CultureInfo.InvariantCulture);

    private static string Escape(string value)
    {
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (char.IsControl(ch) || ch is '\u2028' or '\u2029')
                    {
                        sb.Append("\\u").Append(((int)ch).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ch);
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    private static JsonObject ItemJson(DriftItem item) => new()
    {
        ["kind"] = item.Kind.ToString(),
        ["severity"] = item.Severity.ToString().ToLowerInvariant(),
        ["object"] = item.ObjectPath,
        ["message"] = item.Message,
        ["expected"] = item.Expected,
        ["actual"] = item.Actual,
    };

    private static string Describe(DriftKind kind) => kind switch
    {
        DriftKind.MissingTable => "A table in the EF Core model does not exist in the database.",
        DriftKind.ExtraTable => "A table exists in the database but not in the EF Core model.",
        DriftKind.MissingColumn => "A mapped column does not exist in the database.",
        DriftKind.ExtraColumn => "A column exists in the database but is not mapped.",
        DriftKind.ColumnTypeMismatch => "A column's store type differs from the model.",
        DriftKind.NullabilityMismatch => "A column's nullability differs from the model.",
        DriftKind.DefaultValueMismatch => "A column's default value differs from the model.",
        DriftKind.MissingIndex => "An index in the model does not exist in the database.",
        DriftKind.ExtraIndex => "An index exists in the database but not in the model.",
        DriftKind.IndexDefinitionMismatch => "An index has the same name but different columns or uniqueness.",
        DriftKind.PendingModelChanges => "The model has changes not yet captured in the migrations snapshot.",
        _ => kind.ToString(),
    };
}
