using Microsoft.EntityFrameworkCore;

namespace SqlSchemaDriftWatch.Tests;

public class GeneratedColumnTests
{
    private static CatalogDump LiveItems(bool isGenerated) => new()
    {
        Dialect = SqlDialect.PostgreSql,
        Tables = [new CatalogTable("public", "items")],
        Columns = [new CatalogColumn("public", "items", "total", "numeric(18,2)", false, "(price * qty)", IsGenerated: isGenerated)],
    };

    private static SchemaModel ModelItems()
    {
        var model = new SchemaModel(SqlDialect.PostgreSql);
        model.AddTable("public", "items").Columns.Add(new SchemaColumn("total", "numeric(18,2)", false, null));
        return model;
    }

    [Fact]
    public void Postgres_GeneratedColumn_DoesNotReportDefaultMismatch()
    {
        var live = new PostgresSchemaReader().Build(LiveItems(isGenerated: true));

        Assert.Empty(new SchemaComparer().Compare(ModelItems(), live));
    }

    [Fact]
    public void Postgres_NonGeneratedColumn_StillReportsDefaultMismatch()
    {
        var live = new PostgresSchemaReader().Build(LiveItems(isGenerated: false));

        var item = Assert.Single(new SchemaComparer().Compare(ModelItems(), live));
        Assert.Equal(DriftKind.DefaultValueMismatch, item.Kind);
    }

    [Fact]
    public void ModelSchemaReader_MarksComputedColumns()
    {
        var options = new DbContextOptionsBuilder<GeneratedItemDb>().UseSqlite("Data Source=:memory:").Options;
        using var context = new GeneratedItemDb(options);

        var table = Assert.Single(ModelSchemaReader.Read(context).Tables);
        var generated = table.Columns.Where(c => c.IsGenerated).Select(c => c.Name).ToList();

        Assert.Equal(["Sum"], generated);
    }

    private sealed class GeneratedItem
    {
        public int Id { get; set; }

        public int A { get; set; }

        public int B { get; set; }

        public int Sum { get; set; }
    }

    private sealed class GeneratedItemDb(DbContextOptions<GeneratedItemDb> options) : DbContext(options)
    {
        public DbSet<GeneratedItem> Items => Set<GeneratedItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<GeneratedItem>(e => e.Property(x => x.Sum).HasComputedColumnSql("A + B"));
        }
    }
}
