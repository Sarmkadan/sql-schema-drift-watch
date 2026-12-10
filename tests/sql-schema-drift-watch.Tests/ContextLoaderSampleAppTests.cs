using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SqlSchemaDriftWatch.Cli;

namespace SqlSchemaDriftWatch.Tests;

public sealed class ContextLoaderSampleAppTests : IDisposable
{
    private readonly string _workDir = Directory.CreateTempSubdirectory("schema-drift-sample-").FullName;

    [SkippableFact]
    public async Task Check_ReturnsCleanThenDrift_AfterManualIndex()
    {
        var appPath = BuildSampleApp();
        var connection = $"Data Source={Path.Combine(_workDir, "sample.db")}";

        await using (var context = ContextLoader.Create(appPath, "SampleDb", null, connection))
        {
            await context.Database.EnsureCreatedAsync();
        }

        var cleanReport = Path.Combine(_workDir, "clean.txt");
        Assert.Equal(0, await RunCheckAsync(appPath, connection, cleanReport));

        using (var sqlite = new SqliteConnection(connection))
        {
            sqlite.Open();
            using var command = sqlite.CreateCommand();
            command.CommandText = "CREATE INDEX manual_product_name ON Products (Name)";
            command.ExecuteNonQuery();
        }

        var driftReport = Path.Combine(_workDir, "drift.txt");
        Assert.Equal(1, await RunCheckAsync(appPath, connection, driftReport));
        Assert.Contains("manual_product_name", await File.ReadAllTextAsync(driftReport));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_workDir, recursive: true);
    }

    private static Task<int> RunCheckAsync(string appPath, string connection, string outputPath) =>
        Program.Main([
            "check",
            "--assembly", appPath,
            "--context", "SampleDb",
            "--connection", connection,
            "--fail-on", "warning",
            "--output", outputPath,
        ]);

    /// <summary>
    /// Copies the fixture to a temp folder and builds it there, so no bin/obj output lands in the repository.
    /// Skips the test when the dotnet CLI cannot be started.
    /// </summary>
    private string BuildSampleApp()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SampleApp");
        var projectDir = Path.Combine(_workDir, "SampleApp");
        CopyDirectory(source, projectDir);

        var project = Path.Combine(projectDir, "SampleApp.csproj");
        var outputDir = Path.Combine(_workDir, "out");
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(project);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("Debug");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(outputDir);
        startInfo.ArgumentList.Add("--nologo");

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("dotnet did not start.");
        }
        catch (Win32Exception)
        {
            Skip.If(true, "The dotnet CLI is not available, so the sample app cannot be built.");
            throw;
        }

        using (process)
        {
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"Building the sample app failed:\n{stdout}\n{stderr.Result}");
        }

        return Path.Combine(outputDir, "SampleApp.dll");
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
    }
}
