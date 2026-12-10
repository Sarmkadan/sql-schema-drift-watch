using System.Data.Common;
using System.Globalization;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Reads a SQLite schema through <c>sqlite_master</c> and the <c>table_info</c>, <c>index_list</c> and <c>index_info</c> pragmas.
/// </summary>
public sealed class SqliteSchemaReader : IDatabaseSchemaReader
{
    public SqlDialect Dialect => SqlDialect.Sqlite;

    public async Task<SchemaModel> ReadAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await DatabaseSchemaReaders.EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        var model = new SchemaModel(SqlDialect.Sqlite);

        var tables = await DatabaseSchemaReaders.QueryAsync(
            connection,
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name",
            cancellationToken).ConfigureAwait(false);

        foreach (var tableRow in tables)
        {
            var tableName = CatalogDump.Text(tableRow[0]);
            var table = model.AddTable(null, tableName);

            var columns = await DatabaseSchemaReaders.QueryAsync(connection, $"PRAGMA table_info({Quote(tableName)})", cancellationToken).ConfigureAwait(false);
            foreach (var row in columns.OrderBy(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)))
            {
                // cid, name, type, notnull, dflt_value, pk
                var isPrimaryKey = CatalogDump.Flag(row[5]);
                var type = CatalogDump.Text(row[2]);
                var isRowIdAlias = isPrimaryKey && string.Equals(type, "INTEGER", StringComparison.OrdinalIgnoreCase);
                table.Columns.Add(new SchemaColumn(
                    CatalogDump.Text(row[1]),
                    type,
                    IsNullable: !CatalogDump.Flag(row[3]) && !isRowIdAlias,
                    DefaultSql: CatalogDump.NullableText(row[4]),
                    IsIdentity: isRowIdAlias));
            }

            var indexes = await DatabaseSchemaReaders.QueryAsync(connection, $"PRAGMA index_list({Quote(tableName)})", cancellationToken).ConfigureAwait(false);
            foreach (var row in indexes)
            {
                // seq, name, unique, origin, partial
                var origin = CatalogDump.Text(row[3]);
                if (origin == "pk")
                {
                    continue;
                }

                var indexName = CatalogDump.Text(row[1]);
                var keyColumns = await DatabaseSchemaReaders.QueryAsync(connection, $"PRAGMA index_info({Quote(indexName)})", cancellationToken).ConfigureAwait(false);
                var names = keyColumns
                    .OrderBy(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture))
                    .Select(r => CatalogDump.Text(r[2]))
                    .ToList();
                table.Indexes.Add(new SchemaIndex(indexName, names, CatalogDump.Flag(row[2])));
            }
        }

        return model;
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
