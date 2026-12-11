using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SqlSchemaDriftWatch.Tests;

public sealed class Customer
{
    public int Id { get; set; }

    public string Email { get; set; } = string.Empty;

    public string? Name { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public List<Order> Orders { get; set; } = [];
}

public sealed class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public decimal Total { get; set; }

    public string? Note { get; set; }
}

public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(e =>
        {
            e.Property(c => c.Email).IsRequired().HasMaxLength(200);
            e.Property(c => c.IsActive).HasDefaultValue(true);
            e.Property(c => c.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            e.HasIndex(c => c.Email).IsUnique();
        });
        modelBuilder.Entity<Order>(e =>
        {
            e.HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.CustomerId);
        });
    }
}

/// <summary>
/// Lets the CLI create <see cref="ShopDb"/> the way <c>dotnet ef</c> does. The placeholder connection is never opened;
/// callers pass the real connection string through <c>--connection</c>.
/// </summary>
public sealed class ShopDbDesignTimeFactory : IDesignTimeDbContextFactory<ShopDb>
{
    public ShopDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ShopDb>().UseSqlite("Data Source=schema-drift-placeholder.db").Options);
}

/// <summary>
/// An in-memory SQLite database created from <see cref="ShopDb"/>'s create script, optionally edited
/// to simulate hotfixes applied directly to production.
/// </summary>
public sealed class ShopDatabase : IDisposable
{
    private ShopDatabase(SqliteConnection connection, ShopDb context)
    {
        Connection = connection;
        Context = context;
    }

    public SqliteConnection Connection { get; }

    public ShopDb Context { get; }

    public static ShopDatabase Create(Func<string, string>? editScript = null)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var context = new ShopDb(new DbContextOptionsBuilder<ShopDb>().UseSqlite(connection).Options);
        var script = context.Database.GenerateCreateScript();
        if (editScript is not null)
        {
            var edited = editScript(script);
            Assert.NotEqual(script, edited);
            script = edited;
        }

        using var command = connection.CreateCommand();
        command.CommandText = script;
        command.ExecuteNonQuery();
        return new ShopDatabase(connection, context);
    }

    public void Execute(string sql)
    {
        using var command = Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        Context.Dispose();
        Connection.Dispose();
    }
}
