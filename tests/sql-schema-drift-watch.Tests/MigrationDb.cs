using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace SqlSchemaDriftWatch.Tests;

public sealed class MigrationTicket
{
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public int Priority { get; set; }
}

/// <summary>
/// A context whose schema is built by the hand-written migrations in <c>Migrations/</c>.
/// <see cref="MapTitleIndex"/> adds an index that no migration creates, to simulate a model change without a migration.
/// </summary>
public sealed class MigrationDb(DbContextOptions<MigrationDb> options, bool mapTitleIndex) : DbContext(options)
{
    public bool MapTitleIndex { get; } = mapTitleIndex;

    public DbSet<MigrationTicket> Tickets => Set<MigrationTicket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MigrationTicket>(e =>
        {
            e.Property(t => t.Title).IsRequired().HasMaxLength(200);
            e.Property(t => t.Priority).HasDefaultValue(0);
            e.HasIndex(t => t.Priority);
            if (MapTitleIndex)
            {
                e.HasIndex(t => t.Title);
            }
        });
    }
}

/// <summary>
/// Makes EF Core cache a separate model for each <see cref="MigrationDb.MapTitleIndex"/> value. Without it,
/// the two variants share one cache entry because the context CLR type is the same.
/// </summary>
public sealed class MigrationDbModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime) =>
        (base.Create(context, designTime), ((MigrationDb)context).MapTitleIndex);
}
