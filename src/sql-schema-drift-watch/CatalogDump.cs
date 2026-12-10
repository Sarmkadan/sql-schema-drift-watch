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

    public static CatalogDump FromJson(string json) =>
        JsonSerializer.Deserialize<CatalogDump>(json, _json) ?? throw new FormatException("Catalog dump is empty.");

    public string ToJson() => JsonSerializer.Serialize(this, _json);

    internal static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    internal static string? NullableText(object? value) => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);

    internal static bool Flag(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s is "1" or "t" or "true" or "YES" or "yes",
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
    };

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
    int? Scale = null);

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
        var byKey = new Dictionary<string, SchemaTable>(StringComparer.OrdinalIgnoreCase);

        foreach (var table in dump.Tables)
        {
            if (IsSystemSchema(table.Schema))
            {
                continue;
            }

            byKey[$"{table.Schema}.{table.Name}"] = model.AddTable(table.Schema, table.Name);
        }

        foreach (var column in dump.Columns)
        {
            if (!byKey.TryGetValue($"{column.Schema}.{column.Table}", out var table))
            {
                continue;
            }

            table.Columns.Add(new SchemaColumn(column.Name, FormatType(column), column.IsNullable, FormatDefault(column), column.IsIdentity));
        }

        foreach (var index in dump.Indexes)
        {
            if (index.IsPrimary || !byKey.TryGetValue($"{index.Schema}.{index.Table}", out var table))
            {
                continue;
            }

            table.Indexes.Add(new SchemaIndex(index.Name, index.Columns, index.IsUnique, index.Filter));
        }

        return model;
    }

    protected abstract bool IsSystemSchema(string schema);

    protected abstract string FormatType(CatalogColumn column);

    protected virtual string? FormatDefault(CatalogColumn column) => column.Default;
}

