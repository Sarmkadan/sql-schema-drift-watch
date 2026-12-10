namespace SqlSchemaDriftWatch;

/// <summary>
/// The kind of difference found between the EF Core model and the live database.
/// </summary>
public enum DriftKind
{
    MissingTable,
    ExtraTable,
    MissingColumn,
    ExtraColumn,
    ColumnTypeMismatch,
    NullabilityMismatch,
    DefaultValueMismatch,
    MissingIndex,
    ExtraIndex,
    IndexDefinitionMismatch,
    PendingModelChanges,
}

public enum DriftSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// One typed drift finding. <see cref="ObjectPath"/> is <c>schema.table</c>, <c>schema.table.column</c>
/// or <c>schema.table.index</c> (without the schema on SQLite) and is what ignore rules match against.
/// </summary>
public sealed record DriftItem(
    DriftKind Kind,
    DriftSeverity Severity,
    string ObjectPath,
    string Message,
    string? Expected = null,
    string? Actual = null);

/// <summary>
/// The threshold at which a check run should fail the build.
/// </summary>
public enum FailOn
{
    Never,
    Info,
    Warning,
    Error,
}

public static class DriftOutcome
{
    public const int Clean = 0;
    public const int DriftFound = 1;
    public const int UsageError = 2;

    /// <summary>
    /// Computes the process exit code: 1 when any item reaches the <paramref name="failOn"/> threshold, otherwise 0.
    /// </summary>
    public static int ExitCode(IEnumerable<DriftItem> items, FailOn failOn)
    {
        if (failOn == FailOn.Never)
        {
            return Clean;
        }

        var threshold = failOn switch
        {
            FailOn.Info => DriftSeverity.Info,
            FailOn.Warning => DriftSeverity.Warning,
            _ => DriftSeverity.Error,
        };

        return items.Any(i => i.Severity >= threshold) ? DriftFound : Clean;
    }

    public static FailOn ParseFailOn(string value) => value.ToLowerInvariant() switch
    {
        "never" or "none" => FailOn.Never,
        "info" => FailOn.Info,
        "warning" or "warn" => FailOn.Warning,
        "error" => FailOn.Error,
        _ => throw new FormatException($"Unknown --fail-on value '{value}'. Use error, warning, info or never."),
    };
}
