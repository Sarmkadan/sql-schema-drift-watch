using Microsoft.EntityFrameworkCore;

namespace SqlSchemaDriftWatch.Tests;

public class ModelSchemaReaderTests
{
    [Fact]
    public void Read_SkipsTablesExcludedFromMigrations()
    {
        var options = new DbContextOptionsBuilder<ExcludedTablesDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new ExcludedTablesDb(options);

        var model = ModelSchemaReader.Read(context);

        Assert.Equal(["Kept"], model.Tables.Select(t => t.Name));
    }

    [Fact]
    public void Read_OrdersTablesBySchemaThenName()
    {
        var options = new DbContextOptionsBuilder<TableOrderDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new TableOrderDb(options);

        var model = ModelSchemaReader.Read(context);

        // Names compare ordinally, so "Zeta" (upper case) sorts before "alpha".
        Assert.Equal(
            [(null, "Zeta"), (null, "alpha"), ("audit", "Entries")],
            model.Tables.Select(t => (t.Schema, t.Name)));
    }

    [Fact]
    public void Read_HonoursColumnOrder()
    {
        var options = new DbContextOptionsBuilder<ColumnOrderDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new ColumnOrderDb(options);

        var table = Assert.Single(ModelSchemaReader.Read(context).Tables);

        // Explicitly ordered columns come first by their order; unordered columns follow in model order.
        Assert.Equal(["Code", "Price", "Id", "Name", "Note"], table.Columns.Select(c => c.Name));
    }

    [Fact]
    public void Read_AlternateKeyBecomesUniqueIndexAndPrimaryKeyDoesNot()
    {
        var options = new DbContextOptionsBuilder<AlternateKeyDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new AlternateKeyDb(options);

        var table = Assert.Single(ModelSchemaReader.Read(context).Tables);

        var index = Assert.Single(table.Indexes);
        Assert.True(index.IsUnique);
        Assert.Equal(["Code"], index.Columns);
        Assert.DoesNotContain(table.Indexes, i => i.Columns.Contains("Id"));
    }

    [Fact]
    public void Read_OwnedTypeColumnsLiveInOwnerTable()
    {
        var options = new DbContextOptionsBuilder<OwnedAddressDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new OwnedAddressDb(options);

        var model = ModelSchemaReader.Read(context);

        var table = Assert.Single(model.Tables);
        Assert.Equal("Customers", table.Name);
        Assert.Contains("Address_Street", table.Columns.Select(c => c.Name));
        Assert.Contains("Address_City", table.Columns.Select(c => c.Name));
    }

    [Theory]
    [InlineData("Count", "5")]
    [InlineData("Label", "'n/a'")]
    [InlineData("Flag", "1")]
    [InlineData("Stamp", "CURRENT_TIMESTAMP")]
    public void Read_DefaultValueRendering(string column, string expectedDefault)
    {
        var options = new DbContextOptionsBuilder<DefaultValueDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new DefaultValueDb(options);

        var table = Assert.Single(ModelSchemaReader.Read(context).Tables);

        Assert.Equal(expectedDefault, table.FindColumn(column)!.DefaultSql);
    }

    [Fact]
    public void Read_NullabilityFollowsNullableAnnotations()
    {
        var options = new DbContextOptionsBuilder<NullabilityDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new NullabilityDb(options);

        var table = Assert.Single(ModelSchemaReader.Read(context).Tables);

        Assert.True(table.FindColumn("Nickname")!.IsNullable);
        Assert.False(table.FindColumn("Email")!.IsNullable);
    }

    private sealed class KeptRow
    {
        public int Id { get; set; }
    }

    private sealed class ScratchRow
    {
        public int Id { get; set; }
    }

    public sealed class ExcludedTablesDb(DbContextOptions<ExcludedTablesDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<KeptRow>(b =>
            {
                b.ToTable("Kept");
                b.HasKey(x => x.Id);
            });
            modelBuilder.Entity<ScratchRow>(b =>
            {
                b.ToTable("Scratch", t => t.ExcludeFromMigrations());
                b.HasKey(x => x.Id);
            });
        }
    }

    private sealed class ZetaRow
    {
        public int Id { get; set; }
    }

    private sealed class AlphaRow
    {
        public int Id { get; set; }
    }

    private sealed class EntryRow
    {
        public int Id { get; set; }
    }

    public sealed class TableOrderDb(DbContextOptions<TableOrderDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ZetaRow>(b =>
            {
                b.ToTable("Zeta");
                b.HasKey(x => x.Id);
            });
            modelBuilder.Entity<AlphaRow>(b =>
            {
                b.ToTable("alpha");
                b.HasKey(x => x.Id);
            });
            modelBuilder.Entity<EntryRow>(b =>
            {
                b.ToTable("Entries", "audit");
                b.HasKey(x => x.Id);
            });
        }
    }

    private sealed class OrderedRow
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";

        public string Code { get; set; } = "";

        public decimal Price { get; set; }

        public string? Note { get; set; }
    }

    public sealed class ColumnOrderDb(DbContextOptions<ColumnOrderDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OrderedRow>(b =>
            {
                b.ToTable("Ordered");
                b.HasKey(x => x.Id);
                b.Property(x => x.Code).HasColumnOrder(0);
                b.Property(x => x.Price).HasColumnOrder(1);
            });
        }
    }

    private sealed class ProductRow
    {
        public int Id { get; set; }

        public string Code { get; set; } = "";
    }

    public sealed class AlternateKeyDb(DbContextOptions<AlternateKeyDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ProductRow>(b =>
            {
                b.ToTable("Products");
                b.HasKey(x => x.Id);
                b.HasAlternateKey(x => x.Code);
            });
        }
    }

    private sealed class CustomerRow
    {
        public int Id { get; set; }

        public Address Address { get; set; } = new();
    }

    private sealed class Address
    {
        public string Street { get; set; } = "";

        public string City { get; set; } = "";
    }

    public sealed class OwnedAddressDb(DbContextOptions<OwnedAddressDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CustomerRow>(b =>
            {
                b.ToTable("Customers");
                b.HasKey(x => x.Id);
                b.OwnsOne(x => x.Address);
            });
        }
    }

    private sealed class DefaultsRow
    {
        public int Id { get; set; }

        public int Count { get; set; }

        public string Label { get; set; } = "";

        public bool Flag { get; set; }

        public string Stamp { get; set; } = "";
    }

    // Literal defaults render through the SQLite type mapping. EF Core rejects a literal and a SQL default on the
    // same property (StoreGenerationConvention), so the "DefaultValueSql wins over a literal" branch cannot be
    // reached through a valid model; Stamp only pins the SQL default itself.
    public sealed class DefaultValueDb(DbContextOptions<DefaultValueDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<DefaultsRow>(b =>
            {
                b.ToTable("Defaults");
                b.HasKey(x => x.Id);
                b.Property(x => x.Count).HasDefaultValue(5);
                b.Property(x => x.Label).HasDefaultValue("n/a");
                b.Property(x => x.Flag).HasDefaultValue(true);
                b.Property(x => x.Stamp).HasDefaultValueSql("CURRENT_TIMESTAMP");
            });
        }
    }

    private sealed class ContactRow
    {
        public int Id { get; set; }

        public string Email { get; set; } = "";

        public string? Nickname { get; set; }
    }

    public sealed class NullabilityDb(DbContextOptions<NullabilityDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ContactRow>(b =>
            {
                b.ToTable("Contacts");
                b.HasKey(x => x.Id);
            });
        }
    }
}
