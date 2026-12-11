namespace SqlSchemaDriftWatch.Tests;

public class CatalogFlagTests
{
    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("True", true)]
    [InlineData("t", true)]
    [InlineData("Y", true)]
    [InlineData("yes", true)]
    [InlineData("Yes", true)]
    [InlineData("1", true)]
    [InlineData("2", true)]
    [InlineData(" on ", true)]
    [InlineData("FALSE", false)]
    [InlineData("f", false)]
    [InlineData("N", false)]
    [InlineData("no", false)]
    [InlineData("0", false)]
    [InlineData("off", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Flag_ParsesTextualBooleans(string? input, bool expected) =>
        Assert.Equal(expected, CatalogDump.Flag(input));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Flag_PassesBoolsThrough(bool value) =>
        Assert.Equal(value, CatalogDump.Flag(value));

    public static TheoryData<object, bool> NumericValues => new()
    {
        { 1L, true },
        { 0, false },
        { (short)5, true },
        { 1.0m, true },
    };

    [Theory]
    [MemberData(nameof(NumericValues))]
    public void Flag_ParsesNumericValues(object value, bool expected) =>
        Assert.Equal(expected, CatalogDump.Flag(value));

    [Fact]
    public void Flag_RejectsGarbage()
    {
        var ex = Assert.Throws<FormatException>(() => CatalogDump.Flag("maybe"));

        Assert.Equal("Cannot interpret 'maybe' as a boolean catalog flag.", ex.Message);
    }

    [Fact]
    public void Postgres_Build_ExistingFixturesStillBuildWithCatalogFlags()
    {
        var dump = CatalogDump.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "postgres-catalog.json")));

        var schema = new PostgresSchemaReader().Build(dump);

        var orders = schema.FindTable("public", "orders")!;
        Assert.True(orders.FindColumn("note")!.IsNullable);
        Assert.False(orders.FindColumn("customer_id")!.IsNullable);
        Assert.Contains(orders.Indexes, i => i.Name == "ix_dba_orders_total");
    }
}
