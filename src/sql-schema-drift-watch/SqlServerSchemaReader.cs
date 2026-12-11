using System.Data.Common;
using System.Globalization;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Reads a SQL Server schema from the <c>sys</c> catalog views (<c>sys.tables</c>, <c>sys.columns</c>,
/// <c>sys.types</c>, <c>sys.default_constraints</c>, <c>sys.indexes</c>, <c>sys.index_columns</c>).
/// </summary>
public sealed class SqlServerSchemaReader : CatalogSchemaReader
{
    internal const string TablesSql = """
        SELECT s.name, t.name
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
        WHERE t.is_ms_shipped = 0 AND t.temporal_type <> 1
        ORDER BY s.name, t.name
        """;

    internal const string ColumnsSql = """
        SELECT s.name, t.name, c.name, ty.name, c.max_length, c.precision, c.scale, c.is_nullable, dc.definition, c.is_identity
        FROM sys.columns c
        JOIN sys.tables t ON t.object_id = c.object_id
        JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
        WHERE t.is_ms_shipped = 0
        ORDER BY s.name, t.name, c.column_id
        """;

    internal const string IndexesSql = """
        SELECT s.name, t.name, i.name, i.is_unique, i.is_primary_key,
               STRING_AGG(CAST(c.name AS nvarchar(max)), NCHAR(31)) WITHIN GROUP (ORDER BY ic.key_ordinal),
               i.filter_definition
        FROM sys.indexes i
        JOIN sys.tables t ON t.object_id = i.object_id
        JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE t.is_ms_shipped = 0 AND i.type > 0 AND i.is_hypothetical = 0
        GROUP BY s.name, t.name, i.name, i.is_unique, i.is_primary_key, i.filter_definition
        ORDER BY s.name, t.name, i.name
        """;

    public override SqlDialect Dialect => SqlDialect.SqlServer;

    public override async Task<CatalogDump> DumpAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await DatabaseSchemaReaders.EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        var dump = new CatalogDump { Dialect = SqlDialect.SqlServer };

        foreach (var row in await DatabaseSchemaReaders.QueryAsync(connection, TablesSql, cancellationToken).ConfigureAwait(false))
        {
            dump.Tables.Add(new CatalogTable(CatalogDump.Text(row[0]), CatalogDump.Text(row[1])));
        }

        foreach (var row in await DatabaseSchemaReaders.QueryAsync(connection, ColumnsSql, cancellationToken).ConfigureAwait(false))
        {
            dump.Columns.Add(new CatalogColumn(
                CatalogDump.Text(row[0]),
                CatalogDump.Text(row[1]),
                CatalogDump.Text(row[2]),
                CatalogDump.Text(row[3]),
                CatalogDump.Flag(row[7]),
                CatalogDump.NullableText(row[8]),
                CatalogDump.Flag(row[9]),
                CatalogDump.Number(row[4]),
                CatalogDump.Number(row[5]),
                CatalogDump.Number(row[6])));
        }

        foreach (var row in await DatabaseSchemaReaders.QueryAsync(connection, IndexesSql, cancellationToken).ConfigureAwait(false))
        {
            dump.Indexes.Add(new CatalogIndex(
                CatalogDump.Text(row[0]),
                CatalogDump.Text(row[1]),
                CatalogDump.Text(row[2]),
                CatalogDump.Flag(row[3]),
                CatalogDump.Flag(row[4]),
                CatalogDump.Text(row[5]).Split('\u001f', StringSplitOptions.RemoveEmptyEntries).ToList(),
                CatalogDump.NullableText(row[6])));
        }

        return dump;
    }

    protected override StringComparer IdentifierComparer => StringComparer.OrdinalIgnoreCase;

    protected override bool IsSystemSchema(string schema) => schema is "sys" or "INFORMATION_SCHEMA";

    /// <summary>
    /// Renders <c>sys.types</c> name plus length/precision the way EF Core writes SQL Server store types.
    /// </summary>
    protected override string FormatType(CatalogColumn column)
    {
        var name = column.DataType.ToLowerInvariant();
        switch (name)
        {
            case "nvarchar":
            case "nchar":
                return column.MaxLength is null ? name
                    : column.MaxLength < 0 ? $"{name}(max)"
                    : string.Create(CultureInfo.InvariantCulture, $"{name}({column.MaxLength / 2})");
            case "varchar":
            case "char":
            case "varbinary":
            case "binary":
                return column.MaxLength is null ? name
                    : column.MaxLength < 0 ? $"{name}(max)"
                    : string.Create(CultureInfo.InvariantCulture, $"{name}({column.MaxLength})");
            case "decimal":
            case "numeric":
                return column.Precision is null ? name
                    : string.Create(CultureInfo.InvariantCulture, $"{name}({column.Precision},{column.Scale ?? 0})");
            case "datetime2":
            case "datetimeoffset":
            case "time":
                return column.Scale is null or 7 ? name
                    : string.Create(CultureInfo.InvariantCulture, $"{name}({column.Scale})");
            default:
                return name;
        }
    }
}
