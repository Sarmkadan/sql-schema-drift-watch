using Microsoft.EntityFrameworkCore;
using SqlSchemaDriftWatch.Cli;

namespace SqlSchemaDriftWatch.Tests
{
    public class FindContextTypeTests
    {
        [Fact]
        public void Find_AmbiguousShortName_ListsFullNames()
        {
            var ex = Assert.Throws<InvalidOperationException>(
                () => ContextLoader.FindContextType(typeof(ShopDb).Assembly, "TenantDb"));

            Assert.Contains("ambiguous", ex.Message, StringComparison.Ordinal);
            Assert.Contains("SqlSchemaDriftWatch.Tests.Billing.TenantDb", ex.Message, StringComparison.Ordinal);
            Assert.Contains("SqlSchemaDriftWatch.Tests.Catalog.TenantDb", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Sequence contains", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Find_FullName_ResolvesAmbiguity()
        {
            Assert.Equal(
                typeof(SqlSchemaDriftWatch.Tests.Catalog.TenantDb),
                ContextLoader.FindContextType(typeof(ShopDb).Assembly, "SqlSchemaDriftWatch.Tests.Catalog.TenantDb"));
        }

        [Fact]
        public void Find_CaseInsensitiveFallback()
        {
            Assert.Equal(typeof(ShopDb), ContextLoader.FindContextType(typeof(ShopDb).Assembly, "shopdb"));
        }

        [Fact]
        public void Find_NestedTypeWithDot()
        {
            var nested = typeof(Outer.InnerDb);

            Assert.Equal(nested, ContextLoader.FindContextType(typeof(ShopDb).Assembly, "SqlSchemaDriftWatch.Tests.Outer.InnerDb"));
            Assert.Equal(nested, ContextLoader.FindContextType(typeof(ShopDb).Assembly, "InnerDb"));
        }

        [Fact]
        public void Find_Unknown_ListsAvailableSorted()
        {
            var ex = Assert.Throws<InvalidOperationException>(
                () => ContextLoader.FindContextType(typeof(ShopDb).Assembly, "Nope"));

            Assert.Contains("Available:", ex.Message, StringComparison.Ordinal);
            Assert.Contains("SqlSchemaDriftWatch.Tests.ShopDb", ex.Message, StringComparison.Ordinal);

            var billing = ex.Message.IndexOf("SqlSchemaDriftWatch.Tests.Billing.TenantDb", StringComparison.Ordinal);
            var catalog = ex.Message.IndexOf("SqlSchemaDriftWatch.Tests.Catalog.TenantDb", StringComparison.Ordinal);
            var shop = ex.Message.IndexOf("SqlSchemaDriftWatch.Tests.ShopDb", StringComparison.Ordinal);
            Assert.True(billing >= 0 && billing < catalog && catalog < shop, ex.Message);
        }
    }

    public sealed class Outer
    {
        public sealed class InnerDb : DbContext
        {
        }
    }
}

namespace SqlSchemaDriftWatch.Tests.Billing
{
    public sealed class TenantDb : DbContext
    {
    }
}

namespace SqlSchemaDriftWatch.Tests.Catalog
{
    public sealed class TenantDb : DbContext
    {
    }
}
