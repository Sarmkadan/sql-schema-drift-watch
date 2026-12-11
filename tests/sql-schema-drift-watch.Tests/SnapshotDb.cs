using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SqlSchemaDriftWatch.Tests;

public sealed class Widget
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// A context whose model matches <see cref="SnapshotShopDbModelSnapshot"/>.
/// </summary>
public sealed class SnapshotShopDb(DbContextOptions<SnapshotShopDb> options) : DbContext(options)
{
    public DbSet<Widget> Widgets => Set<Widget>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Widget>(e =>
        {
            e.Property(w => w.Name).IsRequired();
        });
    }
}

/// <summary>
/// A context with a <c>Colour</c> shadow property that <see cref="StaleSnapshotShopDbModelSnapshot"/> does not describe.
/// </summary>
public sealed class StaleSnapshotShopDb(DbContextOptions<StaleSnapshotShopDb> options) : DbContext(options)
{
    public DbSet<Widget> Widgets => Set<Widget>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Widget>(e =>
        {
            e.Property(w => w.Name).IsRequired();
            e.Property<string?>("Colour");
        });
    }
}

[DbContext(typeof(SnapshotShopDb))]
internal sealed partial class SnapshotShopDbModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.0");

        modelBuilder.Entity("SqlSchemaDriftWatch.Tests.Widget", b =>
        {
            b.Property<int>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("INTEGER");

            b.Property<string>("Name")
                .IsRequired()
                .HasColumnType("TEXT");

            b.HasKey("Id");

            b.ToTable("Widgets");
        });
    }
}

[DbContext(typeof(StaleSnapshotShopDb))]
internal sealed partial class StaleSnapshotShopDbModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.0");

        modelBuilder.Entity("SqlSchemaDriftWatch.Tests.Widget", b =>
        {
            b.Property<int>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("INTEGER");

            b.Property<string>("Name")
                .IsRequired()
                .HasColumnType("TEXT");

            b.HasKey("Id");

            b.ToTable("Widgets");
        });
    }
}
