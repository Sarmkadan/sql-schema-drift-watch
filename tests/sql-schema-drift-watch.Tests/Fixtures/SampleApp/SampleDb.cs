using Microsoft.EntityFrameworkCore;

namespace SampleApp;

public sealed class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public sealed class SampleDb : DbContext
{
    public DbSet<Product> Products => Set<Product>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        if (!options.IsConfigured)
        {
            options.UseSqlite("Data Source=sample.db");
        }
    }
}
