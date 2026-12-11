using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Raw catalog rows as returned by the PostgreSQL or SQL Server catalog queries. Dumps can be saved
/// with <c>--save-catalog</c> and replayed offline, which is how the server readers are tested.
/// </summary>
public sealed class CatalogDump
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public SqlDialect Dialect { get; set; }

    public List<CatalogTable> Tables { get; set; } = [];

    public List<CatalogColumn> Columns { get; set; } = [];

    public List<CatalogIndex> Indexes { get; set; } = [];

    /// <summary>
    /// Parses and validates a dump. Missing or <c>null</c> collections become empty lists, and a null
    /// <c>schema</c> becomes an empty string.
    /// </summary>
    /// <exception cref="FormatException">The JSON is malformed, empty, or has a missing or invalid field.</exception>
    public static CatalogDump FromJson(string json)
    {
        CatalogDump? dump;
        try
        {
            dump = JsonSerializer.Deserialize<CatalogDump>(json, _json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Catalog dump is not valid JSON: {ex.Message}", ex);
        }

        if (dump is null)
        {
            throw new FormatException("Catalog dump is empty.");
        }

        dump.Validate();
        return dump;
    }

    public string ToJson() => JsonSerializer.Serialize(this, _json);

    private void Validate()
    {
        Tables ??= [];
        Columns ??= [];
        Indexes ??= [];

        if (!Enum.IsDefined(Dialect))
        {
            throw new FormatException($"Catalog dump: dialect {(int)Dialect} is not a known SQL dialect.");
        }

        for (var i = 0; i < Tables.Count; i++)
        {
            var table = Tables[i] ?? throw new FormatException($"Catalog dump: tables[{i}] is null.");
            if (string.IsNullOrEmpty(table.Name))
            {
                throw new FormatException($"Catalog dump: tables[{i}] has no 'name'.");
            }

            Tables[i] = table with { Schema = table.Schema ?? string.Empty };
        }

        for (var i = 0; i < Columns.Count; i++)
        {
            var column = Columns[i] ?? throw new FormatException($"Catalog dump: columns[{i}] is null.");
            if (string.IsNullOrEmpty(column.Table))
            {
                throw new FormatException($"Catalog dump: columns[{i}] has no 'table'.");
            }

            if (string.IsNullOrEmpty(column.Name))
            {
                throw new FormatException($"Catalog dump: columns[{i}] has no 'name'.");
            }

            if (string.IsNullOrEmpty(column.DataType))
            {
                throw new FormatException($"Catalog dump: columns[{i}] has no 'dataType'.");
            }

            Columns[i] = column with { Schema = column.Schema ?? string.Empty };
        }

        for (var i = 0; i < Indexes.Count; i++)
        {
            var index = Indexes[i] ?? throw new FormatException($"Catalog dump: indexes[{i}] is null.");
            if (string.IsNullOrEmpty(index.Table))
            {
                throw new FormatException($"Catalog dump: indexes[{i}] has no 'table'.");
            }

            if (string.IsNullOrEmpty(index.Name))
            {
                throw new FormatException($"Catalog dump: indexes[{i}] has no 'name'.");
            }

            if (index.Columns is null)
            {
                throw new FormatException($"Catalog dump: indexes[{i}] has no 'columns'.");
            }

            Indexes[i] = index with { Schema = index.Schema ?? string.Empty };
        }
    }

    internal static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    internal static string? NullableText(object? value) => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);

    internal static bool Flag(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => ParseFlagText(s),
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
    };

    private static readonly HashSet<string> _trueFlagWords = new(StringComparer.OrdinalIgnoreCase) { "t", "true", "y", "yes", "on" };

    private static readonly HashSet<string> _falseFlagWords = new(StringComparer.OrdinalIgnoreCase) { "f", "false", "n", "no", "off" };

    /// <summary>
    /// Interprets text from a catalog row. Whitespace is trimmed; empty text is <c>false</c>; an integer is
    /// true when non-zero; words are matched case-insensitively.
    /// </summary>
    /// <exception cref="FormatException">The trimmed text is not an integer or a known boolean word.</exception>
    private static bool ParseFlagText(string text)
    {
        var s = text.Trim();
        if (s.Length == 0)
        {
            return false;
        }

        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return number != 0;
        }

        if (_trueFlagWords.Contains(s))
        {
            return true;
        }

        if (_falseFlagWords.Contains(s))
        {
            return false;
        }

        throw new FormatException($"Cannot interpret '{s}' as a boolean catalog flag.");
    }

    internal static int? Number(object? value) => value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
}

public sealed record CatalogTable(string Schema, string Name);

public sealed record CatalogColumn(
    string Schema,
    string Table,
    string Name,
    string DataType,
    bool IsNullable,
    string? Default = null,
    bool IsIdentity = false,
    int? MaxLength = null,
    int? Precision = null,
    int? Scale = null,
    bool IsGenerated = false);

public sealed record CatalogIndex(string Schema, string Table, string Name, bool IsUnique, bool IsPrimary, List<string> Columns, string? Filter = null);

/// <summary>
/// Shared logic for readers that query a server catalog into a <see cref="CatalogDump"/> and then build the schema from it.
/// </summary>
public abstract class CatalogSchemaReader : IDatabaseSchemaReader
{
    public abstract SqlDialect Dialect { get; }

    public async Task<SchemaModel> ReadAsync(System.Data.Common.DbConnection connection, CancellationToken cancellationToken = default) =>
        Build(await DumpAsync(connection, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Runs the catalog queries and returns the raw rows.
    /// </summary>
    public abstract Task<CatalogDump> DumpAsync(System.Data.Common.DbConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds a schema from catalog rows; system schemas and primary-key indexes are dropped.
    /// </summary>
    public SchemaModel Build(CatalogDump dump)
    {
        ArgumentNullException.ThrowIfNull(dump);
        var model = new SchemaModel(Dialect);
        var byKey = new Dictionary<(string Schema, string Table), SchemaTable>(new TableKeyComparer(IdentifierComparer));

        foreach (var table in dump.Tables)
        {
            if (IsSystemSchema(table.Schema))
            {
                continue;
            }

            byKey[(table.Schema, table.Name)] = model.AddTable(table.Schema, table.Name);
        }

        foreach (var column in dump.Columns)
        {
            if (!byKey.TryGetValue((column.Schema, column.Table), out var table))
            {
                continue;
            }

            table.Columns.Add(new SchemaColumn(column.Name, FormatType(column), column.IsNullable, FormatDefault(column), column.IsIdentity, column.IsGenerated));
        }

        foreach (var index in dump.Indexes)
        {
            if (index.IsPrimary || !byKey.TryGetValue((index.Schema, index.Table), out var table))
            {
                continue;
            }

            table.Indexes.Add(new SchemaIndex(index.Name, index.Columns, index.IsUnique, index.Filter));
        }

        return model;
    }

    /// <summary>
    /// Compares schema and table names when matching catalog rows to tables. Ordinal for dialects with
    /// case-sensitive quoted identifiers, OrdinalIgnoreCase for dialects whose default collation is case-insensitive.
    /// </summary>
    protected virtual StringComparer IdentifierComparer => StringComparer.OrdinalIgnoreCase;

    protected abstract bool IsSystemSchema(string schema);

    protected abstract string FormatType(CatalogColumn column);

    protected virtual string? FormatDefault(CatalogColumn column) => column.Default;

    private sealed class TableKeyComparer(StringComparer comparer) : IEqualityComparer<(string Schema, string Table)>
    {
        public bool Equals((string Schema, string Table) x, (string Schema, string Table) y) =>
            comparer.Equals(x.Schema, y.Schema) && comparer.Equals(x.Table, y.Table);

        public int GetHashCode((string Schema, string Table) obj) =>
            HashCode.Combine(comparer.GetHashCode(obj.Schema), comparer.GetHashCode(obj.Table));
    }
}

