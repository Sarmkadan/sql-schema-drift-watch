# sql-schema-drift-watch

`schema-drift` compares the schema your EF Core model expects with the schema a live database actually has, and reports hotfix drift: indexes a DBA added by hand, columns someone altered at 2 a.m., tables nobody owns. It catches the drift before the next migration fails on it or quietly overwrites it.

## Why

EF Core migrations assume the database looks exactly like the last snapshot. In practice production gets patched directly: a missing index is created during an incident, a column is widened, a backup table is left behind. Nothing tells the team until `dotnet ef database update` fails or a migration drops the DBA's index.

Migration-diff tools compare one migration with another. This tool compares the **model** with the **live database**, so it sees changes that never went through migrations at all.

## What it reports

| Kind | Default severity |
| --- | --- |
| `MissingTable`, `MissingColumn` | error |
| `ColumnTypeMismatch`, `NullabilityMismatch` | error |
| `MissingIndex` | error if unique, otherwise warning |
| `ExtraIndex` | error if unique (it can reject EF inserts), otherwise warning |
| `IndexDefinitionMismatch` | error if unique, otherwise warning |
| `ExtraColumn` | error if NOT NULL without default (EF inserts fail), otherwise warning |
| `ExtraTable`, `DefaultValueMismatch` | warning |
| `PendingModelChanges` | warning: the model has changed since the migrations snapshot |

Types and defaults are normalized per engine, so `int4` equals `integer`, `((0))` equals `0`, and `'x'::text` equals `'x'`.

Supported engines: SQLite (pragmas), PostgreSQL (`information_schema` + `pg_catalog`), SQL Server (`sys` views).

Tables managed by the engine or an extension are not compared: PostgreSQL partitions (`relispartition`), tables owned by extensions (`pg_depend` with `deptype = 'e'`), and SQL Server system-versioned temporal history tables (`temporal_type = 1`). The partitioned parent table itself is still compared.

## Install

Requires the .NET 10 SDK. The application being checked must use EF Core 10.

```bash
git clone https://github.com/Sarmkadan/sql-schema-drift-watch
cd sql-schema-drift-watch
dotnet pack src/sql-schema-drift-watch.Cli -c Release -o ./artifacts
dotnet tool install --tool-path ./tools --add-source ./artifacts SqlSchemaDriftWatch.Tool
```

The library (`SqlSchemaDriftWatch`) can also be referenced directly to run checks from integration tests.

## Quick start

Build your application, then point the tool at its output:

```bash
schema-drift check \
  --assembly src/Shop/bin/Release/net10.0/Shop.dll \
  --context ShopDb \
  --connection "Host=prod-replica;Database=shop;Username=readonly" \
  --ignore schema-drift.yml \
  --fail-on error
```

```
SEVERITY  KIND                OBJECT                      DETAILS
--------  ------------------  --------------------------  -------
error     ColumnTypeMismatch  public.orders.total         Column public.orders.total has type numeric(12,2), the model expects numeric(18,2).
warning   ExtraIndex          public.orders.ix_hot_total  Index public.orders.ix_hot_total (total) exists in the database but not in the model.

2 drift item(s): 1 error(s), 1 warning(s), 0 ignored.
```

Prefer the `SCHEMA_DRIFT_CONNECTION` environment variable over `--connection` in CI: a password on the command line is visible in the process list and in logs that echo commands. An explicit `--connection` takes precedence when both are set; when neither is set, the context's own connection string is used.

```bash
export SCHEMA_DRIFT_CONNECTION="Host=prod-replica;Database=shop;Username=readonly;Password=$DB_PASSWORD"
schema-drift check --assembly src/Shop/bin/Release/net10.0/Shop.dll --context ShopDb --ignore schema-drift.yml
```

The context is created the same way `dotnet ef` does it (an `IDesignTimeDbContextFactory`, the application host, or a parameterless constructor). The tool connects through the application's own database provider, so no drivers are bundled.

Options:

- `--format table|json|sarif` and `--output report.sarif` for code-scanning uploads.
- `--fail-on error|warning|info|never` - exit code `1` when drift reaches the threshold, `0` otherwise, `2` on usage or connection errors.
- `--save-catalog catalog.json` - record the raw PostgreSQL / SQL Server catalog rows for offline replay and bug reports.

### Ignore rules

Objects owned by DBAs or other tools go into a YAML file:

```yaml
ignore:
  - "dbo.__RefactorLog"           # a table, including its columns and indexes
  - "audit_*"                     # any table starting with audit_ (SQLite has no schema)
  - pattern: "*.*.IX_dba_*"       # DBA indexes on any table
    kinds: [ExtraIndex]
    reason: performance indexes managed by the DBA team
```

`*` matches inside one dotted segment, `**` across segments, `?` one character. Matching is case-insensitive. Object paths are `schema.table`, `schema.table.column` and `schema.table.index`.

### Adopting intentional drift

When a hotfix should stay, map it in the model (for example add `HasIndex(o => o.Total)`), then:

```bash
schema-drift adopt --assembly Shop.dll --context ShopDb --name AdoptOrderTotalIndex --output-dir src/Shop/Migrations
```

This writes a migration with empty `Up`/`Down` (the database already has the change), its designer file, and a regenerated model snapshot. The adopted drift items are listed in a comment at the top of the migration.

Adopt only makes sense when the database already has everything the model declares. If the check still reports a missing table, column or index, a column type or nullability mismatch, or an index definition mismatch, `adopt` refuses by default: it prints each blocker to stderr (`<Kind> <ObjectPath>: <Message>`), writes nothing and exits with 1. Fix the model or the database, or pass `--on-mismatch ignore` to write the migration anyway (the snapshot will then claim objects the database does not have). Extra database objects and default-value differences do not block adoption.

If the model already matches the migrations snapshot and has no pending changes, `adopt` prints `Nothing to adopt: the model already matches the migrations snapshot.` and writes nothing.

`--on-mismatch` accepts `fail` (default) or `ignore`; any other value is a usage error.

## Development

```bash
dotnet build
dotnet test
```

Tests are offline. SQLite tests build an in-memory database from the model and apply hand-made drift; the PostgreSQL and SQL Server readers are tested against recorded catalog dumps in `tests/sql-schema-drift-watch.Tests/Fixtures`.

## Roadmap

- Foreign keys, check constraints and filtered/partial index predicates
- Included columns (SQL Server) and index sort order
- Sequences and identity seed/increment
- Views and multiple schemas filters (`--schema`)
- MySQL / MariaDB reader
- Baseline file to accept existing drift and only fail on new items
- GitHub Action wrapper with SARIF upload

Out of scope: fix scripts for non-EF schemas, stored procedures and triggers, data drift.

## License

MIT - see [LICENSE](LICENSE).
