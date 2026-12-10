namespace SqlSchemaDriftWatch;

/// <summary>
/// The database engines understood by the readers and the type normalizer.
/// </summary>
public enum SqlDialect
{
    Sqlite,
    PostgreSql,
    SqlServer,
}

public static class SqlDialectExtensions
{
    /// <summary>
    /// Gets the schema a database uses for objects created without an explicit schema.
    /// </summary>
    public static string? DefaultSchema(this SqlDialect dialect) => dialect switch
    {
        SqlDialect.PostgreSql => "public",
        SqlDialect.SqlServer => "dbo",
        _ => null,
    };

    /// <summary>
    /// Maps an EF Core provider name (for example <c>Npgsql.EntityFrameworkCore.PostgreSQL</c>) to a dialect.
    /// </summary>
    public static SqlDialect FromProviderName(string? providerName)
    {
        if (providerName is null)
        {
            throw new NotSupportedException("The DbContext has no configured database provider.");
        }

        if (providerName.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            return SqlDialect.Sqlite;
        }

        if (providerName.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            || providerName.Contains("PostgreSQL", StringComparison.OrdinalIgnoreCase))
        {
            return SqlDialect.PostgreSql;
        }

        if (providerName.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            return SqlDialect.SqlServer;
        }

        throw new NotSupportedException($"Database provider '{providerName}' is not supported. Supported: SQLite, PostgreSQL (Npgsql), SQL Server.");
    }

    public static SqlDialect Parse(string value) => value.ToLowerInvariant() switch
    {
        "sqlite" => SqlDialect.Sqlite,
        "postgres" or "postgresql" or "npgsql" => SqlDialect.PostgreSql,
        "sqlserver" or "mssql" => SqlDialect.SqlServer,
        _ => throw new FormatException($"Unknown dialect '{value}'. Use sqlite, postgres or sqlserver."),
    };
}
