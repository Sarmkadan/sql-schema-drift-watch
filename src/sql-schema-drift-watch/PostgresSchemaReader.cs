using System.Data.Common;
using System.Text;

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
                string text => ParseTextArray(text),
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

    /// <summary>
    /// Parses the textual form of a one-dimensional PostgreSQL array (<c>{a,"b,c"}</c>). Elements are
    /// separated by commas, surrounding whitespace of unquoted elements is dropped, double-quoted elements
    /// keep their content verbatim (including commas, spaces and braces) and accept <c>\"</c> and <c>\\</c>
    /// escapes. An unquoted <c>NULL</c> element is skipped; a quoted <c>"NULL"</c> is a regular name.
    /// </summary>
    /// <param name="text">Array literal, with or without the outer braces. Must not be <see langword="null"/>.</param>
    /// <returns>Element values in input order; an empty list for <c>{}</c> or blank input.</returns>
    /// <exception cref="FormatException">The literal has an unterminated quote, a missing closing brace, or an empty element.</exception>
    internal static List<string> ParseTextArray(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var source = text.Trim();
        var start = 0;
        var end = source.Length;
        if (source.StartsWith('{'))
        {
            if (!source.EndsWith('}'))
            {
                throw new FormatException("Malformed array literal: missing closing brace.");
            }

            start = 1;
            end = source.Length - 1;
        }

        var items = new List<string>();
        var i = SkipWhitespace(source, start, end);
        if (i == end)
        {
            return items;
        }

        while (true)
        {
            i = SkipWhitespace(source, i, end);
            if (i < end && source[i] == '"')
            {
                var (value, next) = ReadQuotedElement(source, i + 1, end);
                items.Add(value);
                i = next;
            }
            else
            {
                var (value, escaped, next) = ReadUnquotedElement(source, i, end);
                // an unquoted NULL is the SQL null marker, not a name
                if (escaped || !value.Equals("NULL", StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(value);
                }

                i = next;
            }

            i = SkipWhitespace(source, i, end);
            if (i == end)
            {
                return items;
            }

            if (source[i] != ',')
            {
                throw new FormatException($"Malformed array literal: unexpected '{source[i]}' at position {i}.");
            }

            i++;
        }
    }

    private static int SkipWhitespace(string source, int index, int end)
    {
        while (index < end && char.IsWhiteSpace(source[index]))
        {
            index++;
        }

        return index;
    }

    private static (string Value, int Next) ReadQuotedElement(string source, int index, int end)
    {
        var builder = new StringBuilder();
        while (index < end)
        {
            var c = source[index];
            if (c == '\\')
            {
                if (index + 1 >= end)
                {
                    break;
                }

                builder.Append(source[index + 1]);
                index += 2;
            }
            else if (c == '"')
            {
                return (builder.ToString(), index + 1);
            }
            else
            {
                builder.Append(c);
                index++;
            }
        }

        throw new FormatException("Malformed array literal: unterminated quoted element.");
    }

    private static (string Value, bool Escaped, int Next) ReadUnquotedElement(string source, int index, int end)
    {
        var builder = new StringBuilder();
        var significant = 0;
        var escaped = false;
        while (index < end && source[index] != ',')
        {
            var c = source[index];
            if (c == '\\')
            {
                index++;
                if (index >= end)
                {
                    throw new FormatException("Malformed array literal: dangling escape character.");
                }

                escaped = true;
                builder.Append(source[index]);
                significant = builder.Length;
            }
            else if (c == '"')
            {
                throw new FormatException("Malformed array literal: quote inside unquoted element.");
            }
            else
            {
                builder.Append(c);
                if (!char.IsWhiteSpace(c))
                {
                    significant = builder.Length;
                }
            }

            index++;
        }

        if (significant == 0)
        {
            throw new FormatException("Malformed array literal: empty element.");
        }

        return (builder.ToString(0, significant), escaped, index);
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
