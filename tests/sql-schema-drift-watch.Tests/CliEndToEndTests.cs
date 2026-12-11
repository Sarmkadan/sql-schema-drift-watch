using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SqlSchemaDriftWatch.Cli;

namespace SqlSchemaDriftWatch.Tests;

/// <summary>
/// Drives <see cref="Program.Main"/> against a real SQLite file, using this test assembly as the application assembly.
/// </summary>
[Collection(ConsoleRedirectGroup.Name)]
public sealed class CliEndToEndTests
{
    [Fact]
    public async Task Check_CleanDatabase_ReturnsZeroAndSaysClean()
    {
        using var db = new ShopFixture();

        var (exitCode, stdout, _) = await RunAsync(CheckArgs(db));

        Assert.Equal(0, exitCode);
        Assert.Contains("No schema drift found (0 ignored).", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_HotfixIndex_FailOnWarning_ReturnsOne()
    {
        using var db = new ShopFixture("CREATE INDEX IX_dba_Orders_Total ON Orders (Total);");

        var (exitCode, stdout, _) = await RunAsync(CheckArgs(db, "--fail-on", "warning"));

        Assert.Equal(1, exitCode);
        Assert.Contains("ExtraIndex", stdout, StringComparison.Ordinal);
        Assert.Contains("Orders.IX_dba_Orders_Total", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_HotfixIndex_DefaultFailOn_ReturnsZero()
    {
        using var db = new ShopFixture("CREATE INDEX IX_dba_Orders_Total ON Orders (Total);");

        var (exitCode, _, _) = await RunAsync(CheckArgs(db));

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Check_JsonOutputFile_ContainsItem()
    {
        using var db = new ShopFixture("CREATE INDEX IX_dba_Orders_Total ON Orders (Total);");
        var reportPath = Path.Combine(db.DirectoryPath, "report.json");

        var (_, stdout, _) = await RunAsync(CheckArgs(db, "--format", "json", "--output", reportPath));

        Assert.Equal(string.Empty, stdout);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("summary").GetProperty("warnings").GetInt32());
        Assert.Equal("ExtraIndex", root.GetProperty("items")[0].GetProperty("kind").GetString());
        Assert.Equal("Sqlite", root.GetProperty("dialect").GetString());
    }

    [Fact]
    public async Task Check_IgnoreFile_SuppressesItem()
    {
        using var db = new ShopFixture("CREATE INDEX IX_dba_Orders_Total ON Orders (Total);");
        var ignorePath = Path.Combine(db.DirectoryPath, "ignore.yml");
        await File.WriteAllTextAsync(ignorePath, "ignore:\n  - \"*.IX_dba_*\"\n");

        var (exitCode, stdout, _) = await RunAsync(CheckArgs(db, "--fail-on", "warning", "--ignore", ignorePath));

        Assert.Equal(0, exitCode);
        Assert.Contains("(1 ignored)", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_SaveCatalogOnSqlite_ReturnsTwo()
    {
        using var db = new ShopFixture();
        var catalogPath = Path.Combine(db.DirectoryPath, "catalog.json");

        var (exitCode, _, stderr) = await RunAsync(CheckArgs(db, "--save-catalog", catalogPath));

        Assert.Equal(2, exitCode);
        Assert.Contains("only available for PostgreSQL and SQL Server", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(catalogPath));
    }

    [Fact]
    public async Task Check_DroppedUniqueIndex_ReturnsOne()
    {
        using var db = new ShopFixture("DROP INDEX \"IX_Customers_Email\";");

        var (exitCode, _, _) = await RunAsync(CheckArgs(db));

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Adopt_WritesThreeFiles_ReturnsZero()
    {
        using var db = new ShopFixture();
        var migrationsDir = Path.Combine(db.DirectoryPath, "Migrations");

        var (exitCode, stdout, _) = await RunAsync(
            "adopt", "--assembly", AppAssembly, "--context", "ShopDb", "--connection", db.ConnectionString,
            "--name", "AdoptE2E", "--output-dir", migrationsDir);

        Assert.Equal(0, exitCode);
        var files = Directory.GetFiles(migrationsDir).Select(Path.GetFileName).ToList();
        Assert.Contains(files, f => f!.EndsWith("_AdoptE2E.cs", StringComparison.Ordinal) && !f.EndsWith(".Designer.cs", StringComparison.Ordinal));
        Assert.Contains(files, f => f!.EndsWith("_AdoptE2E.Designer.cs", StringComparison.Ordinal));
        Assert.Contains("ShopDbModelSnapshot.cs", files);
        Assert.Contains("Wrote empty migration", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adopt_MissingName_ReturnsTwo()
    {
        using var db = new ShopFixture();

        var (exitCode, _, stderr) = await RunAsync(
            "adopt", "--assembly", AppAssembly, "--context", "ShopDb", "--connection", db.ConnectionString,
            "--output-dir", Path.Combine(db.DirectoryPath, "Migrations"));

        Assert.Equal(2, exitCode);
        Assert.Contains("--name is required", stderr, StringComparison.Ordinal);
    }

    private static string AppAssembly => typeof(ShopDb).Assembly.Location;

    private static string[] CheckArgs(ShopFixture db, params string[] extra) =>
    [
        "check", "--assembly", AppAssembly, "--context", "ShopDb", "--connection", db.ConnectionString,
        .. extra,
    ];

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            var exitCode = await Program.Main(args);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    /// <summary>
    /// A temp directory holding <c>shop.db</c>, created from <see cref="ShopDb"/>'s create script plus optional extra SQL.
    /// </summary>
    private sealed class ShopFixture : IDisposable
    {
        public ShopFixture(params string[] extraSql)
        {
            DirectoryPath = Directory.CreateTempSubdirectory("schema-drift-e2e-").FullName;
            var databasePath = Path.Combine(DirectoryPath, "shop.db");
            ConnectionString = $"Data Source={databasePath}";

            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using (var context = new ShopDb(new DbContextOptionsBuilder<ShopDb>().UseSqlite(connection).Options))
            {
                ExecuteSql(connection, context.Database.GenerateCreateScript());
            }

            foreach (var sql in extraSql)
            {
                ExecuteSql(connection, sql);
            }
        }

        public string DirectoryPath { get; }

        public string ConnectionString { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(DirectoryPath, recursive: true);
        }

        private static void ExecuteSql(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
