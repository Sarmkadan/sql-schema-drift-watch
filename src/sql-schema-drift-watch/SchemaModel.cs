namespace SqlSchemaDriftWatch;

/// <summary>
/// A provider-neutral description of a relational schema: tables, columns and indexes.
/// Both the EF Core model and the live database are projected into this shape before comparison.
/// </summary>
public sealed class SchemaModel
{
    public SchemaModel(SqlDialect dialect)
    {
        Dialect = dialect;
    }

    public SqlDialect Dialect { get; }

    public List<SchemaTable> Tables { get; } = [];

    public SchemaTable AddTable(string? schema, string name)
    {
        var table = new SchemaTable(schema, name);
        Tables.Add(table);
        return table;
    }

    public SchemaTable? FindTable(string? schema, string name)
    {
        var defaultSchema = Dialect.DefaultSchema();
        var wantedSchema = schema ?? defaultSchema;
        return Tables.FirstOrDefault(t =>
            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.Schema ?? defaultSchema, wantedSchema, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// A table with its columns (in ordinal order) and secondary indexes. Primary keys are not listed as indexes.
/// </summary>
public sealed class SchemaTable
{
    public SchemaTable(string? schema, string name)
    {
        Schema = string.IsNullOrEmpty(schema) ? null : schema;
        Name = name;
    }

    public string? Schema { get; }

    public string Name { get; }

    public List<SchemaColumn> Columns { get; } = [];

    public List<SchemaIndex> Indexes { get; } = [];

    public SchemaColumn? FindColumn(string name) =>
        Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Gets the dotted path used in reports and ignore rules, using <paramref name="defaultSchema"/> when the table has none.
    /// </summary>
    public string PathFor(string? defaultSchema)
    {
        var schema = Schema ?? defaultSchema;
        return schema is null ? Name : $"{schema}.{Name}";
    }
}

/// <summary>
/// A column. <see cref="StoreType"/> is the raw provider type as written by EF Core or reported by the catalog.
/// </summary>
public sealed record SchemaColumn(string Name, string StoreType, bool IsNullable, string? DefaultSql, bool IsIdentity = false, bool IsGenerated = false);

/// <summary>
/// A secondary index or unique constraint, with key columns in key order. <see cref="Filter"/> is the
/// predicate of a filtered (partial) index, or <c>null</c> when the index covers every row.
/// </summary>
public sealed record SchemaIndex(string Name, IReadOnlyList<string> Columns, bool IsUnique, string? Filter = null)
{
    public string Describe() =>
        $"{(IsUnique ? "UNIQUE " : string.Empty)}({string.Join(", ", Columns)})" + (Filter is null ? string.Empty : $" WHERE {Filter}");
}
