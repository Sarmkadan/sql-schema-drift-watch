namespace SqlSchemaDriftWatch;

/// <summary>
/// Compares the schema EF Core expects with the live schema and produces typed <see cref="DriftItem"/> records.
/// </summary>
public sealed class SchemaComparer
{
    /// <summary>
    /// Gets table names that are never reported as extra (EF Core's own bookkeeping tables).
    /// </summary>
    public ISet<string> InfrastructureTables { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "__EFMigrationsHistory",
        "__EFMigrationsLock",
    };

    public IReadOnlyList<DriftItem> Compare(SchemaModel expected, SchemaModel actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        var dialect = expected.Dialect;
        var defaultSchema = dialect.DefaultSchema();
        var items = new List<DriftItem>();
        var matched = new HashSet<SchemaTable>();

        foreach (var table in expected.Tables)
        {
            var path = table.PathFor(defaultSchema);
            var live = actual.FindTable(table.Schema ?? defaultSchema, table.Name);
            if (live is null)
            {
                items.Add(new DriftItem(DriftKind.MissingTable, DriftSeverity.Error, path, $"Table {path} is in the model but not in the database."));
                continue;
            }

            matched.Add(live);
            CompareColumns(dialect, path, table, live, items);
            CompareIndexes(dialect, path, table, live, items);
        }

        foreach (var live in actual.Tables)
        {
            if (matched.Contains(live) || InfrastructureTables.Contains(live.Name))
            {
                continue;
            }

            var path = live.PathFor(defaultSchema);
            items.Add(new DriftItem(DriftKind.ExtraTable, DriftSeverity.Warning, path, $"Table {path} exists in the database but not in the model."));
        }

        return items;
    }

    private static void CompareColumns(SqlDialect dialect, string tablePath, SchemaTable expected, SchemaTable live, List<DriftItem> items)
    {
        foreach (var column in expected.Columns)
        {
            var path = $"{tablePath}.{column.Name}";
            var liveColumn = live.FindColumn(column.Name);
            if (liveColumn is null)
            {
                items.Add(new DriftItem(DriftKind.MissingColumn, DriftSeverity.Error, path, $"Column {path} is in the model but not in the database.", column.StoreType));
                continue;
            }

            var expectedType = SqlNormalizer.NormalizeType(dialect, column.StoreType);
            var actualType = SqlNormalizer.NormalizeType(dialect, liveColumn.StoreType);
            if (expectedType != actualType)
            {
                items.Add(new DriftItem(DriftKind.ColumnTypeMismatch, DriftSeverity.Error, path,
                    $"Column {path} has type {liveColumn.StoreType}, the model expects {column.StoreType}.", column.StoreType, liveColumn.StoreType));
            }

            if (column.IsNullable != liveColumn.IsNullable)
            {
                items.Add(new DriftItem(DriftKind.NullabilityMismatch, DriftSeverity.Error, path,
                    $"Column {path} is {NullText(liveColumn.IsNullable)} in the database, the model expects {NullText(column.IsNullable)}.",
                    NullText(column.IsNullable), NullText(liveColumn.IsNullable)));
            }

            // A generated column's expression is stored as its default in the database; the model keeps it in
            // the computed column SQL instead, so the two are not comparable.
            if (!column.IsGenerated && !liveColumn.IsGenerated)
            {
                var expectedDefault = SqlNormalizer.NormalizeDefault(dialect, column.DefaultSql);
                var actualDefault = SqlNormalizer.NormalizeDefault(dialect, liveColumn.DefaultSql);
                if (!string.Equals(expectedDefault, actualDefault, StringComparison.Ordinal) && !(liveColumn.IsIdentity && expectedDefault is null))
                {
                    items.Add(new DriftItem(DriftKind.DefaultValueMismatch, DriftSeverity.Warning, path,
                        $"Column {path} has default {actualDefault ?? "(none)"}, the model expects {expectedDefault ?? "(none)"}.",
                        expectedDefault, actualDefault));
                }
            }
        }

        foreach (var liveColumn in live.Columns)
        {
            if (expected.FindColumn(liveColumn.Name) is not null)
            {
                continue;
            }

            var path = $"{tablePath}.{liveColumn.Name}";
            var blocksInserts = !liveColumn.IsNullable && liveColumn.DefaultSql is null && !liveColumn.IsIdentity;
            items.Add(new DriftItem(DriftKind.ExtraColumn, blocksInserts ? DriftSeverity.Error : DriftSeverity.Warning, path,
                blocksInserts
                    ? $"Column {path} exists only in the database and is NOT NULL without a default; inserts from EF Core will fail."
                    : $"Column {path} exists in the database but not in the model.",
                Actual: liveColumn.StoreType));
        }
    }

    private static void CompareIndexes(SqlDialect dialect, string tablePath, SchemaTable expected, SchemaTable live, List<DriftItem> items)
    {
        var unmatchedLive = new List<SchemaIndex>(live.Indexes);
        var unmatchedExpected = new List<SchemaIndex>();

        foreach (var index in expected.Indexes)
        {
            var byName = unmatchedLive.FirstOrDefault(i => string.Equals(i.Name, index.Name, StringComparison.OrdinalIgnoreCase));
            if (byName is null)
            {
                unmatchedExpected.Add(index);
                continue;
            }

            unmatchedLive.Remove(byName);
            if (!SameDefinition(dialect, index, byName))
            {
                var path = $"{tablePath}.{index.Name}";
                items.Add(new DriftItem(DriftKind.IndexDefinitionMismatch,
                    index.IsUnique || byName.IsUnique ? DriftSeverity.Error : DriftSeverity.Warning, path,
                    $"Index {path} is {byName.Describe()} in the database, the model expects {index.Describe()}.",
                    index.Describe(), byName.Describe()));
            }
        }

        // Second pass: same key columns under a different name (for example SQLite autoindexes backing unique constraints).
        foreach (var index in unmatchedExpected)
        {
            var path = $"{tablePath}.{index.Name}";
            var byShape = unmatchedLive.FirstOrDefault(i => SameDefinition(dialect, index, i));
            if (byShape is not null)
            {
                unmatchedLive.Remove(byShape);
                continue;
            }

            items.Add(new DriftItem(DriftKind.MissingIndex, index.IsUnique ? DriftSeverity.Error : DriftSeverity.Warning, path,
                $"Index {path} {index.Describe()} is in the model but not in the database.", index.Describe()));
        }

        foreach (var index in unmatchedLive)
        {
            var path = $"{tablePath}.{index.Name}";
            items.Add(new DriftItem(DriftKind.ExtraIndex, index.IsUnique ? DriftSeverity.Error : DriftSeverity.Warning, path,
                $"Index {path} {index.Describe()} exists in the database but not in the model.", Actual: index.Describe()));
        }
    }

    private static bool SameDefinition(SqlDialect dialect, SchemaIndex a, SchemaIndex b) =>
        a.IsUnique == b.IsUnique
        && a.Columns.SequenceEqual(b.Columns, StringComparer.OrdinalIgnoreCase)
        && string.Equals(SqlNormalizer.NormalizeDefault(dialect, a.Filter), SqlNormalizer.NormalizeDefault(dialect, b.Filter), StringComparison.Ordinal);

    private static string NullText(bool nullable) => nullable ? "NULL" : "NOT NULL";
}
