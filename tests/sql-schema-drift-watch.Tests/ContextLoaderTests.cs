using Microsoft.EntityFrameworkCore;
using SqlSchemaDriftWatch.Cli;

namespace SqlSchemaDriftWatch.Tests;

public sealed class ContextLoaderTests
{
    [Fact]
    public void ResolveConnectionString_PrefersExplicitValue()
    {
        var result = ContextLoader.ResolveConnectionString("A", _ => "B");

        Assert.Equal("A", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void ResolveConnectionString_FallsBackToEnvironment(string? explicitValue)
    {
        var requested = new List<string>();

        var result = ContextLoader.ResolveConnectionString(explicitValue, name =>
        {
            requested.Add(name);
            return "B";
        });

        Assert.Equal("B", result);
        Assert.Contains("SCHEMA_DRIFT_CONNECTION", requested);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ResolveConnectionString_NothingSet_ReturnsNull(string? environmentValue)
    {
        var result = ContextLoader.ResolveConnectionString(null, _ => environmentValue);

        Assert.Null(result);
    }

    [Fact]
    public void Create_ContextWithoutFactory_ThrowsReadableError()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ContextLoader.Create(typeof(UnconstructibleDb).Assembly.Location, "UnconstructibleDb", null, "Data Source=:memory:;Password=hunter2"));

        Assert.Contains("UnconstructibleDb", error.Message);
        Assert.Contains("IDesignTimeDbContextFactory", error.Message);
        Assert.DoesNotContain("hunter2", error.Message);
    }
}

/// <summary>A context that the tool cannot construct: no design-time factory and no parameterless constructor.</summary>
public sealed class UnconstructibleDb(DbContextOptions<UnconstructibleDb> options) : DbContext(options);
