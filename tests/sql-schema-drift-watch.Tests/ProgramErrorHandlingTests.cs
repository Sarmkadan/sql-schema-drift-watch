using SqlSchemaDriftWatch.Cli;

namespace SqlSchemaDriftWatch.Tests;

[Collection(ConsoleRedirectGroup.Name)]
public class ProgramErrorHandlingTests
{
    private static async Task<(int ExitCode, string Stderr)> RunMainAsync(params string[] args)
    {
        var error = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured);
        try
        {
            var exitCode = await Program.Main(args);
            return (exitCode, captured.ToString());
        }
        finally
        {
            Console.SetError(error);
        }
    }

    [Fact]
    public async Task Main_IgnorePathIsDirectory_Returns2()
    {
        var directory = Directory.CreateTempSubdirectory("schema-drift-ignore-");
        try
        {
            var (exitCode, stderr) = await RunMainAsync("check", "--ignore", directory.FullName, "--assembly", "x.dll", "--context", "X");

            Assert.Equal(2, exitCode);
            Assert.StartsWith("schema-drift:", stderr, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Main_AssemblyIsNotDotNet_Returns2()
    {
        var directory = Directory.CreateTempSubdirectory("schema-drift-assembly-");
        try
        {
            var badDll = Path.Combine(directory.FullName, "bad.dll");
            await File.WriteAllTextAsync(badDll, "not an assembly");

            var (exitCode, stderr) = await RunMainAsync("check", "--assembly", badDll, "--context", "X");

            Assert.Equal(2, exitCode);
            Assert.Contains("BadImageFormatException", stderr, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Main_DebugVariableOff_PrintsNoStackTrace()
    {
        var previous = Environment.GetEnvironmentVariable("SCHEMA_DRIFT_DEBUG");
        Environment.SetEnvironmentVariable("SCHEMA_DRIFT_DEBUG", null);
        var directory = Directory.CreateTempSubdirectory("schema-drift-assembly-");
        try
        {
            var badDll = Path.Combine(directory.FullName, "bad.dll");
            await File.WriteAllTextAsync(badDll, "not an assembly");

            var (_, stderr) = await RunMainAsync("check", "--assembly", badDll, "--context", "X");

            Assert.DoesNotContain("   at ", stderr, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
            Environment.SetEnvironmentVariable("SCHEMA_DRIFT_DEBUG", previous);
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public static class ConsoleRedirectGroup
{
    public const string Name = "ConsoleRedirect";
}
