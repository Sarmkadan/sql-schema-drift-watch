using System.Data;
using System.Data.Common;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Reads the live schema of a database into a <see cref="SchemaModel"/>.
/// </summary>
public interface IDatabaseSchemaReader
{
    SqlDialect Dialect { get; }

    Task<SchemaModel> ReadAsync(DbConnection connection, CancellationToken cancellationToken = default);
}

public static class DatabaseSchemaReaders
{
    public static IDatabaseSchemaReader For(SqlDialect dialect) => dialect switch
    {
        SqlDialect.Sqlite => new SqliteSchemaReader(),
        SqlDialect.PostgreSql => new PostgresSchemaReader(),
        SqlDialect.SqlServer => new SqlServerSchemaReader(),
        _ => throw new NotSupportedException($"No reader for dialect {dialect}."),
    };

    internal static async Task EnsureOpenAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task<List<object?[]>> QueryAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }
}
