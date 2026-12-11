using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SqlSchemaDriftWatch;

/// <summary>
/// Builds a <see cref="SchemaModel"/> from the schema EF Core expects, using the design-time model
/// and its relational projection (the same source the migrations differ uses).
/// </summary>
public static class ModelSchemaReader
{
    /// <summary>
    /// Reads the design-time model of <paramref name="context"/>.
    /// </summary>
    public static SchemaModel Read(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dialect = SqlDialectExtensions.FromProviderName(context.Database.ProviderName);
        var model = context.GetService<IDesignTimeModel>().Model;
        return Read(model.GetRelationalModel(), dialect);
    }

    /// <summary>
    /// Projects a relational model into a <see cref="SchemaModel"/>. Tables excluded from migrations are skipped.
    /// </summary>
    public static SchemaModel Read(IRelationalModel relationalModel, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(relationalModel);
        var schema = new SchemaModel(dialect);

        foreach (var table in relationalModel.Tables.OrderBy(t => t.Schema).ThenBy(t => t.Name, StringComparer.Ordinal))
        {
            if (table.IsExcludedFromMigrations)
            {
                continue;
            }

            var target = schema.AddTable(table.Schema, table.Name);
            foreach (var column in table.Columns.OrderBy(c => c.Order ?? int.MaxValue))
            {
                target.Columns.Add(new SchemaColumn(column.Name, column.StoreType, column.IsNullable, DefaultSqlOf(column),
                    IsGenerated: !string.IsNullOrWhiteSpace(column.ComputedColumnSql)));
            }

            foreach (var index in table.Indexes)
            {
                target.Indexes.Add(new SchemaIndex(index.Name, index.Columns.Select(c => c.Name).ToList(), index.IsUnique, index.Filter));
            }

            foreach (var constraint in table.UniqueConstraints)
            {
                if (ReferenceEquals(constraint, table.PrimaryKey))
                {
                    continue;
                }

                target.Indexes.Add(new SchemaIndex(constraint.Name, constraint.Columns.Select(c => c.Name).ToList(), IsUnique: true));
            }
        }

        return schema;
    }

    private static string? DefaultSqlOf(IColumn column)
    {
        if (!string.IsNullOrWhiteSpace(column.DefaultValueSql))
        {
            return column.DefaultValueSql;
        }

        var value = column.DefaultValue;
        if (value is null || value is DBNull)
        {
            return null;
        }

        return column.StoreTypeMapping.GenerateSqlLiteral(value);
    }
}
