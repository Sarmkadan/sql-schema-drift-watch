using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SqlSchemaDriftWatch.Tests;

public class HistoryTableTests
{
    private const string CustomHistoryTable = "__ShopMigrations";

    private const string CustomHistoryTableSql =
        "CREATE TABLE \"__ShopMigrations\" (\"MigrationId\" TEXT NOT NULL PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);";

    [Fact]
    public async Task Check_CustomHistoryTable_IsNotReportedAsExtra()
    {
        using var connection = OpenMemoryConnection();
        using var context = CreateContext(connection, CustomHistoryTable);
        CreateDatabase(connection, context, CustomHistoryTableSql);

        var result = await DriftCheck.RunAsync(context);

        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Check_SameTableWithoutOption_IsReportedAsExtra()
    {
        using var connection = OpenMemoryConnection();
        using var context = CreateContext(connection, historyTable: null);
        CreateDatabase(connection, context, CustomHistoryTableSql);

        var result = await DriftCheck.RunAsync(context);

        var item = Assert.Single(result.Items);
        Assert.Equal(DriftKind.ExtraTable, item.Kind);
        Assert.Equal(DriftSeverity.Warning, item.Severity);
        Assert.Equal(CustomHistoryTable, item.ObjectPath);
    }

    [Fact]
    public async Task Check_DefaultHistoryTable_StillIgnored()
    {
        const string defaultHistoryTableSql =
            "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);";

        using (var connection = OpenMemoryConnection())
        using (var context = CreateContext(connection, CustomHistoryTable))
        {
            CreateDatabase(connection, context, defaultHistoryTableSql);

            var result = await DriftCheck.RunAsync(context);

            Assert.Empty(result.Items);
        }

        using (var connection = OpenMemoryConnection())
        using (var context = CreateContext(connection, historyTable: null))
        {
            CreateDatabase(connection, context, defaultHistoryTableSql);

            var result = await DriftCheck.RunAsync(context);

            Assert.Empty(result.Items);
        }
    }

    private static SqliteConnection OpenMemoryConnection()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        return connection;
    }

    private static ShopDb CreateContext(SqliteConnection connection, string? historyTable)
    {
        var options = new DbContextOptionsBuilder<ShopDb>()
            .UseSqlite(connection, o =>
            {
                if (historyTable is not null)
                {
                    o.MigrationsHistoryTable(historyTable);
                }
            })
            .Options;
        return new ShopDb(options);
    }

    private static void CreateDatabase(SqliteConnection connection, ShopDb context, string historySql)
    {
        Execute(connection, context.Database.GenerateCreateScript());
        Execute(connection, historySql);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
