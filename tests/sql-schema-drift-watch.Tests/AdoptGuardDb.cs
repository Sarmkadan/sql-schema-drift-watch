using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SqlSchemaDriftWatch.Tests;

public sealed class AdoptGuardItem
{
    public int Id { get; set; }
}

/// <summary>
/// A context with an application snapshot but no snapshot file on disk, for testing the adopt output-folder guard.
/// </summary>
public sealed class AdoptGuardDb(DbContextOptions<AdoptGuardDb> options) : DbContext(options)
{
    public DbSet<AdoptGuardItem> Items => Set<AdoptGuardItem>();
}

[DbContext(typeof(AdoptGuardDb))]
internal sealed partial class AdoptGuardDbModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdoptGuardItem>(b =>
        {
            b.Property<int>("Id").ValueGeneratedOnAdd();
            b.HasKey("Id");
        });
    }
}
