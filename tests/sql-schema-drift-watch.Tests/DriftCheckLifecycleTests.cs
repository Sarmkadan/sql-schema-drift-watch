using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SqlSchemaDriftWatch.Tests;

public class DriftCheckLifecycleTests
{
    [Fact]
    public async Task RunAsync_PreCancelledToken_ThrowsOperationCanceledException()
    {
        using var db = ShopDatabase.Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            DriftCheck.RunAsync(db.Context, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task RunAsync_ClosedFileDatabase_IsClosedAfterwards()
    {
        var path = Path.Combine(Path.GetTempPath(), $"drift-lifecycle-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<ShopDb>().UseSqlite($"Data Source={path}").Options;
            using (var setup = new ShopDb(options))
            using (var creator = new SqliteConnection($"Data Source={path}"))
            {
                creator.Open();
                using var command = creator.CreateCommand();
                command.CommandText = setup.Database.GenerateCreateScript();
                command.ExecuteNonQuery();
            }

            using var context = new ShopDb(options);
            using var connection = new SqliteConnection($"Data Source={path}");
            Assert.Equal(ConnectionState.Closed, connection.State);

            var result = await DriftCheck.RunAsync(context, connection: connection);

            Assert.Empty(result.Items);
            Assert.Equal(ConnectionState.Closed, connection.State);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task RunAsync_AlreadyOpenConnection_StaysOpen()
    {
        using var db = ShopDatabase.Create();

        var result = await DriftCheck.RunAsync(db.Context, connection: db.Connection);

        Assert.Equal(ConnectionState.Open, db.Connection.State);
        Assert.Empty(result.Items);
    }
}
