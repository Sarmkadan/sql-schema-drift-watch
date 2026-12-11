using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SqlSchemaDriftWatch.Tests;

public class DriftCheckSnapshotTests
{
    [Fact]
    public void CheckSnapshot_NoSnapshot_YieldsNothing()
    {
        using var db = ShopDatabase.Create();

        Assert.Empty(DriftCheck.CheckSnapshot(db.Context));
    }

    [Fact]
    public void CheckSnapshot_MatchingSnapshot_YieldsNothing()
    {
        using var db = CreateDatabase<SnapshotShopDb>(options => new SnapshotShopDb(options));

        Assert.Empty(DriftCheck.CheckSnapshot(db.Context));
    }

    [Fact]
    public void CheckSnapshot_StaleSnapshot_YieldsOneWarningNamedAfterSnapshotType()
    {
        using var db = CreateDatabase<StaleSnapshotShopDb>(options => new StaleSnapshotShopDb(options));

        var item = Assert.Single(DriftCheck.CheckSnapshot(db.Context));

        Assert.Equal(DriftKind.PendingModelChanges, item.Kind);
        Assert.Equal(DriftSeverity.Warning, item.Severity);
        Assert.Equal("StaleSnapshotShopDbModelSnapshot", item.ObjectPath);
    }

    [Fact]
    public async Task RunAsync_StaleSnapshot_ExitCodeFollowsFailOn()
    {
        using var db = CreateDatabase<StaleSnapshotShopDb>(options => new StaleSnapshotShopDb(options));

        var result = await DriftCheck.RunAsync(db.Context, connection: db.Connection);

        Assert.Single(result.Items, i => i.Kind == DriftKind.PendingModelChanges && i.Severity == DriftSeverity.Warning);
        Assert.Equal(0, result.ExitCode(FailOn.Error));
        Assert.Equal(1, result.ExitCode(FailOn.Warning));
    }

    [Fact]
    public async Task RunAsync_IgnoreRuleOnSnapshotName_SuppressesPendingChanges()
    {
        using var db = CreateDatabase<StaleSnapshotShopDb>(options => new StaleSnapshotShopDb(options));
        var rules = new IgnoreRules([
            new IgnoreRule("StaleSnapshotShopDbModelSnapshot", new HashSet<DriftKind> { DriftKind.PendingModelChanges }),
        ]);

        var result = await DriftCheck.RunAsync(db.Context, rules, db.Connection);

        Assert.Empty(result.Items);
        Assert.Single(result.Ignored, i => i.Kind == DriftKind.PendingModelChanges);
        Assert.Equal(0, result.ExitCode(FailOn.Warning));
    }

    private static SnapshotDatabase CreateDatabase<TContext>(Func<DbContextOptions<TContext>, TContext> create)
        where TContext : DbContext
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var context = create(new DbContextOptionsBuilder<TContext>().UseSqlite(connection).Options);
        using var command = connection.CreateCommand();
        command.CommandText = context.Database.GenerateCreateScript();
        command.ExecuteNonQuery();
        return new SnapshotDatabase(connection, context);
    }

    private sealed class SnapshotDatabase(SqliteConnection connection, DbContext context) : IDisposable
    {
        public SqliteConnection Connection { get; } = connection;

        public DbContext Context { get; } = context;

        public void Dispose()
        {
            Context.Dispose();
            Connection.Dispose();
        }
    }
}
