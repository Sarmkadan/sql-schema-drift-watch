using System.Data.Common;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Reads a PostgreSQL schema from <c>information_schema.tables</c> and <c>pg_catalog</c>
/// (<c>pg_attribute</c>, <c>pg_attrdef</c>, <c>pg_index</c>). Types are rendered with <c>format_type</c>,
/// which matches the store types the Npgsql provider writes into the model.
/// </summary>
public sealed class PostgresSchemaReader : CatalogSchemaReader
{
    internal const string TablesSql = """
        SELECT n.nspname, c.relname
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
          AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid AND d.deptype = 'e')
        ORDER BY n.nspname, c.relname
        """;

    internal const string ColumnsSql = """
        SELECT n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod),
               NOT a.attnotnull, pg_get_expr(d.adbin, d.adrelid), a.attidentity <> '', a.attgenerated <> ''
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
        ORDER BY n.nspname, c.relname, a.attnum
        """;

    internal const string IndexesSql = """
        SELECT n.nspname, t.relname, i.relname, ix.indisunique, ix.indisprimary,
               ARRAY(SELECT CASE WHEN k.attnum = 0 THEN pg_get_indexdef(ix.indexrelid, k.ord::int, true)
                                 ELSE a.attname END
                     FROM unnest(ix.indkey) WITH ORDINALITY AS k(attnum, ord)
                     LEFT JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
                     ORDER BY k.ord)::text[],
               pg_get_expr(ix.indpred, ix.indrelid)
        FROM pg_index ix
        JOIN pg_class i ON i.oid = ix.indexrelid
        JOIN pg_class t ON t.oid = ix.indrelid
        JOIN pg_namespace n ON n.oid = t.relnamespace
        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
        ORDER BY n.nspname, t.relname, i.relname
        """;

    public override SqlDialect Dialect => SqlDialect.PostgreSql;

    public override async Task<CatalogDump> DumpAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await DatabaseSchemaReaders.EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        var dump = new CatalogDump { Dialect = SqlDialect.PostgreSql };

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
                CatalogDump.Flag(row[4]),
                CatalogDump.NullableText(row[5]),
                CatalogDump.Flag(row[6]),
                IsGenerated: CatalogDump.Flag(row[7])));
        }

        foreach (var row in await DatabaseSchemaReaders.QueryAsync(connection, IndexesSql, cancellationToken).ConfigureAwait(false))
        {
            var columns = row[5] switch
            {
                string[] array => array.ToList(),
                IEnumerable<object> items => items.Select(CatalogDump.Text).ToList(),
                string text => text.Trim('{', '}').Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(),
                _ => [],
            };
            dump.Indexes.Add(new CatalogIndex(
                CatalogDump.Text(row[0]),
                CatalogDump.Text(row[1]),
                CatalogDump.Text(row[2]),
                CatalogDump.Flag(row[3]),
                CatalogDump.Flag(row[4]),
                columns,
                CatalogDump.NullableText(row[6])));
        }

        return dump;
    }

    protected override StringComparer IdentifierComparer => StringComparer.Ordinal;

    protected override bool IsSystemSchema(string schema) =>
        schema is "pg_catalog" or "information_schema" || schema.StartsWith("pg_toast", StringComparison.Ordinal);

    protected override string FormatType(CatalogColumn column) => column.DataType;

    protected override string? FormatDefault(CatalogColumn column)
    {
        // serial columns are backed by a sequence default; EF models them as identity columns without a default.
        if (column.Default is not null && column.Default.StartsWith("nextval(", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return column.Default;
    }
}
