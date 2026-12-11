using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SqlSchemaDriftWatch.Cli;

public static class Program
{
    private const string Usage = """
        schema-drift - compare an EF Core model with a live database

        Usage:
          schema-drift check --assembly App.dll --context AppDb [options]
          schema-drift adopt --assembly App.dll --context AppDb --name AdoptHotfix --output-dir Migrations [options]

        Common options:
          --connection <string>        Live database connection string (default: $SCHEMA_DRIFT_CONNECTION, then the context's own)
          --startup-assembly <path>    Assembly that hosts the design-time factory or app host
          --ignore <file.yml>          YAML ignore rules for DBA-owned objects

        check options:
          --format table|json|sarif    Output format (default: table)
          --output <file>              Write the report to a file instead of stdout
          --fail-on error|warning|info|never   Exit 1 when drift reaches this severity (default: error)
          --save-catalog <file.json>   Save raw PostgreSQL/SQL Server catalog rows for offline replay

        adopt options:
          --name <MigrationName>       Name of the empty migration to write
          --output-dir <dir>           Migrations folder of the project
          --namespace <ns>             Namespace for the migration (default: the snapshot's)
          --on-mismatch fail|ignore    Refuse to adopt when the database lacks model objects (default: fail)

        Exit codes: 0 clean, 1 drift at or above --fail-on, 2 usage or runtime error, 130 cancelled.
        """;

    public static async Task<int> Main(string[] args)
    {
        CliArguments parsed;
        try
        {
            parsed = CliArguments.Parse(args);
        }
        catch (FormatException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            await Console.Error.WriteLineAsync(Usage);
            return DriftOutcome.UsageError;
        }

        if (parsed.Command == "help")
        {
            Console.WriteLine(Usage);
            return DriftOutcome.Clean;
        }

        try
        {
            return parsed.Command == "adopt" ? await AdoptAsync(parsed) : await CheckAsync(parsed);
        }
        catch (ReflectionTypeLoadException ex)
        {
            var messages = ex.LoaderExceptions.OfType<Exception>().Select(e => e.Message).Distinct(StringComparer.Ordinal);
            await Console.Error.WriteLineAsync("schema-drift: the app assembly could not load some of its types:");
            foreach (var message in messages)
            {
                await Console.Error.WriteLineAsync($"  - {message}");
            }

            return DriftOutcome.UsageError;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or NotSupportedException or IOException or System.Data.Common.DbException)
        {
            await Console.Error.WriteLineAsync($"schema-drift: {ex.Message}");
            return DriftOutcome.UsageError;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("schema-drift: cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            var inner = ex;
            while (inner is TargetInvocationException { InnerException: not null } or AggregateException { InnerExceptions.Count: 1 })
            {
                inner = inner is TargetInvocationException target ? target.InnerException! : ((AggregateException)inner).InnerExceptions[0];
            }

            await Console.Error.WriteLineAsync($"schema-drift: {inner.GetType().Name}: {inner.Message}");
            if (Environment.GetEnvironmentVariable("SCHEMA_DRIFT_DEBUG") == "1")
            {
                await Console.Error.WriteLineAsync(ex.ToString());
            }

            return DriftOutcome.UsageError;
        }
    }

    private static async Task<int> CheckAsync(CliArguments args)
    {
        var format = DriftReportWriter.ParseFormat(args.Get("format") ?? "table");
        var failOn = DriftOutcome.ParseFailOn(args.Get("fail-on") ?? "error");
        var rules = LoadRules(args);

        await using var context = ContextLoader.Create(args.Require("assembly"), args.Require("context"), args.Get("startup-assembly"), args.Get("connection"));

        var saveCatalog = args.Get("save-catalog");
        if (saveCatalog is not null)
        {
            var dialect = SqlDialectExtensions.FromProviderName(context.Database.ProviderName);
            if (DatabaseSchemaReaders.For(dialect) is not CatalogSchemaReader catalogReader)
            {
                throw new NotSupportedException("--save-catalog is only available for PostgreSQL and SQL Server.");
            }

            var dump = await catalogReader.DumpAsync(context.Database.GetDbConnection());
            await File.WriteAllTextAsync(saveCatalog, dump.ToJson());
        }

        var result = await DriftCheck.RunAsync(context, rules);

        var output = args.Get("output");
        if (output is null)
        {
            DriftReportWriter.Write(result, format, Console.Out);
        }
        else
        {
            await using var writer = new StreamWriter(output);
            DriftReportWriter.Write(result, format, writer);
        }

        return result.ExitCode(failOn);
    }

    private static async Task<int> AdoptAsync(CliArguments args)
    {
        var rules = LoadRules(args);
        var name = args.Require("name");
        var outputDir = args.Require("output-dir");
        var onMismatch = args.Get("on-mismatch") ?? "fail";
        if (onMismatch is not ("fail" or "ignore"))
        {
            throw new FormatException($"Unknown --on-mismatch value '{onMismatch}'. Use 'fail' or 'ignore'.");
        }

        await using var context = ContextLoader.Create(args.Require("assembly"), args.Require("context"), args.Get("startup-assembly"), args.Get("connection"));
        var result = await DriftCheck.RunAsync(context, rules);

        var adopted = result.Items.Where(i => i.Kind != DriftKind.PendingModelChanges).ToList();
        var blockers = AdoptMigrationWriter.FindBlockers(adopted);
        if (blockers.Count > 0 && onMismatch == "fail")
        {
            await Console.Error.WriteLineAsync("schema-drift: the database does not contain these model changes, so an empty migration would hide them from future migrations:");
            foreach (var blocker in blockers)
            {
                await Console.Error.WriteLineAsync($"  {blocker.Kind} {blocker.ObjectPath}: {blocker.Message}");
            }

            return DriftOutcome.DriftFound;
        }

        if (context.GetService<IMigrationsAssembly>().ModelSnapshot is not null && !context.Database.HasPendingModelChanges())
        {
            Console.WriteLine("Nothing to adopt: the model already matches the migrations snapshot.");
            return DriftOutcome.Clean;
        }

        var written = AdoptMigrationWriter.Write(context, name, outputDir, adopted, args.Get("namespace"));

        Console.WriteLine($"Wrote empty migration {written.MigrationId}:");
        Console.WriteLine($"  {written.MigrationFile}");
        Console.WriteLine($"  {written.MetadataFile}");
        Console.WriteLine($"  {written.SnapshotFile}");
        if (adopted.Count > 0)
        {
            Console.WriteLine($"Recorded {adopted.Count} drift item(s) in the migration header. Items the model does not map yet stay as drift until you map or ignore them.");
        }

        return DriftOutcome.Clean;
    }

    private static IgnoreRules LoadRules(CliArguments args)
    {
        var path = args.Get("ignore");
        return path is null ? IgnoreRules.Empty : IgnoreRules.Load(path);
    }
}
