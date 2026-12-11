using System.Data;
using Microsoft.Data.Sqlite;

namespace SqlSchemaDriftWatch.Tests;

public class SqliteSchemaReaderTests
{
    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<SqliteConnection> OpenMemoryAsync(string ddl)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await ExecuteAsync(connection, ddl);
        return connection;
    }

    [Fact]
    public async Task Read_QuotedIdentifiers()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE \"my \"\"odd\"\" table\" (\"a b\" TEXT, \"Заказ\" INTEGER);" +
            "CREATE INDEX \"ix \"\"q\"\"\" ON \"my \"\"odd\"\" table\" (\"a b\");");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var table = Assert.Single(model.Tables);
        Assert.Equal("my \"odd\" table", table.Name);
        Assert.Equal(["a b", "Заказ"], table.Columns.Select(c => c.Name));
        var index = Assert.Single(table.Indexes);
        Assert.Equal("ix \"q\"", index.Name);
        Assert.Equal(["a b"], index.Columns);
    }

    [Fact]
    public async Task Read_CompositeIndex_KeepsKeyOrder()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (a INT, b INT, c INT); CREATE INDEX ix ON t (c, a);");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var index = Assert.Single(model.Tables[0].Indexes);
        Assert.Equal("ix", index.Name);
        Assert.Equal(["c", "a"], index.Columns);
        Assert.False(index.IsUnique);
    }

    [Fact]
    public async Task Read_UniqueConstraint_AppearsAsUniqueAutoIndex()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (a INT, b INT, UNIQUE (b, a));");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var index = Assert.Single(model.Tables[0].Indexes);
        Assert.StartsWith("sqlite_autoindex_t_", index.Name, StringComparison.Ordinal);
        Assert.True(index.IsUnique);
        Assert.Equal(["b", "a"], index.Columns);
    }

    [Fact]
    public async Task Read_PrimaryKeyIndex_IsNotListed()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (k TEXT PRIMARY KEY, v TEXT);");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        Assert.Empty(Assert.Single(model.Tables).Indexes);
    }

    [Fact]
    public async Task Read_ViewsAndInternalTables_AreExcluded()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (id INTEGER PRIMARY KEY AUTOINCREMENT); CREATE VIEW v AS SELECT id FROM t;");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var table = Assert.Single(model.Tables);
        Assert.Equal("t", table.Name);
    }

    [Fact]
    public async Task Read_DefaultsAreVerbatim()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (a TEXT DEFAULT 'x', b INT DEFAULT (1+2), c TEXT DEFAULT CURRENT_TIMESTAMP, d INT);");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var columns = model.Tables[0].Columns;
        Assert.Equal("'x'", columns[0].DefaultSql);
        Assert.Equal("1+2", columns[1].DefaultSql);
        Assert.Equal("CURRENT_TIMESTAMP", columns[2].DefaultSql);
        Assert.Null(columns[3].DefaultSql);
    }

    [Fact]
    public async Task Read_IntegerPrimaryKey_IsIdentityAndNotNullable()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (id INTEGER PRIMARY KEY, n TEXT NOT NULL, m TEXT);");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var columns = model.Tables[0].Columns;
        Assert.True(columns[0].IsIdentity);
        Assert.False(columns[0].IsNullable);
        Assert.False(columns[1].IsNullable);
        Assert.True(columns[2].IsNullable);
    }

    [Fact]
    public async Task Read_TablesAreOrderedByName()
    {
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE b (x INT); CREATE TABLE a (x INT); CREATE TABLE C (x INT);");

        // The expected order is whatever SQLite's own ORDER BY name yields on this connection.
        var expected = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                expected.Add(reader.GetString(0));
            }
        }

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        Assert.Equal(3, expected.Count);
        Assert.Equal(expected, model.Tables.Select(t => t.Name));
    }

    [Fact]
    public async Task Read_ExpressionIndex_CurrentBehaviour()
    {
        // Pins current behaviour, not a desired contract: PRAGMA index_info reports a NULL name for an
        // expression key column, and the reader maps that NULL to an empty string.
        await using var connection = await OpenMemoryAsync(
            "CREATE TABLE t (n TEXT); CREATE INDEX ix_lower ON t (lower(n));");

        var model = await new SqliteSchemaReader().ReadAsync(connection);

        var index = Assert.Single(model.Tables[0].Indexes);
        Assert.Equal("ix_lower", index.Name);
        Assert.Equal([""], index.Columns);
    }

    [Fact]
    public async Task Read_ClosedConnection_IsOpened()
    {
        var path = Path.GetTempFileName();
        try
        {
            await using (var setup = new SqliteConnection($"Data Source={path}"))
            {
                await setup.OpenAsync();
                await ExecuteAsync(setup, "CREATE TABLE t (id INTEGER PRIMARY KEY);");
            }

            await using var connection = new SqliteConnection($"Data Source={path}");
            Assert.Equal(ConnectionState.Closed, connection.State);

            var model = await new SqliteSchemaReader().ReadAsync(connection);

            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal("t", Assert.Single(model.Tables).Name);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Read_CancelledToken_Throws()
    {
        await using var connection = await OpenMemoryAsync("CREATE TABLE t (id INTEGER PRIMARY KEY);");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SqliteSchemaReader().ReadAsync(connection, cts.Token));
    }
}
