namespace SqlSchemaDriftWatch.Tests;

public class CatalogReaderFixtureTests
{
    private static CatalogDump Fixture(string name) =>
        CatalogDump.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)));

    private static SchemaModel PostgresModel()
    {
        var model = new SchemaModel(SqlDialect.PostgreSql);
        var customers = model.AddTable(null, "customers");
        customers.Columns.Add(new SchemaColumn("id", "integer", false, null));
        customers.Columns.Add(new SchemaColumn("email", "character varying(200)", false, null));
        customers.Columns.Add(new SchemaColumn("status", "text", false, "'active'"));
        customers.Columns.Add(new SchemaColumn("created_at", "timestamp with time zone", false, "now()"));
        customers.Indexes.Add(new SchemaIndex("ix_customers_email", ["email"], true));
        customers.Indexes.Add(new SchemaIndex("ix_customers_lower_email", ["lower(email::text)"], true));
        var orders = model.AddTable(null, "orders");
        orders.Columns.Add(new SchemaColumn("id", "integer", false, null));
        orders.Columns.Add(new SchemaColumn("customer_id", "integer", false, null));
        orders.Columns.Add(new SchemaColumn("total", "numeric(18,2)", false, null));
        orders.Columns.Add(new SchemaColumn("note", "character varying(500)", false, null));
        orders.Indexes.Add(new SchemaIndex("ix_orders_customer_id", ["customer_id"], false));
        orders.Indexes.Add(new SchemaIndex("ix_orders_unnoted_customer_id", ["customer_id"], false, "note IS NULL"));
        return model;
    }

    [Fact]
    public void Postgres_Build_DropsPrimaryKeysAndSequenceDefaults()
    {
        var schema = new PostgresSchemaReader().Build(Fixture("postgres-catalog.json"));

        var orders = schema.FindTable("public", "orders")!;
        Assert.NotNull(orders);
        Assert.DoesNotContain(orders.Indexes, i => i.Name == "pk_orders");
        Assert.Null(orders.FindColumn("id")!.DefaultSql);
        Assert.Equal(["total", "customer_id"], orders.Indexes.Single(i => i.Name == "ix_dba_orders_total").Columns);
        Assert.True(schema.FindTable(null, "customers")!.FindColumn("id")!.IsIdentity);
    }

    [Fact]
    public void Postgres_Compare_FindsHotfixDrift()
    {
        var live = new PostgresSchemaReader().Build(Fixture("postgres-catalog.json"));

        var items = new SchemaComparer().Compare(PostgresModel(), live);

        Assert.Equal(4, items.Count);
        Assert.Contains(items, i => i is { Kind: DriftKind.ColumnTypeMismatch, ObjectPath: "public.orders.total", Actual: "numeric(12,2)" });
        Assert.Contains(items, i => i is { Kind: DriftKind.NullabilityMismatch, ObjectPath: "public.orders.note" });
        Assert.Contains(items, i => i is { Kind: DriftKind.ExtraIndex, ObjectPath: "public.orders.ix_dba_orders_total" });
        Assert.Contains(items, i => i is { Kind: DriftKind.ExtraTable, ObjectPath: "public.orders_hotfix_copy" });
    }

    [Fact]
    public void Postgres_Build_KeepsExpressionKeysAndPartialFilters()
    {
        var schema = new PostgresSchemaReader().Build(Fixture("postgres-catalog.json"));

        var expression = schema.FindTable("public", "customers")!.Indexes.Single(i => i.Name == "ix_customers_lower_email");
        Assert.Equal(["lower(email::text)"], expression.Columns);
        Assert.Null(expression.Filter);
        var partial = schema.FindTable("public", "orders")!.Indexes.Single(i => i.Name == "ix_orders_unnoted_customer_id");
        Assert.Equal(["customer_id"], partial.Columns);
        Assert.Equal("(note IS NULL)", partial.Filter);
    }

    [Fact]
    public void Postgres_Compare_ReportsPartialIndexFilterDifferenceAsIndexDefinitionMismatch()
    {
        var live = new PostgresSchemaReader().Build(Fixture("postgres-catalog.json"));
        var model = PostgresModel();
        var orders = model.FindTable(null, "orders")!;
        orders.Indexes.Remove(orders.Indexes.Single(i => i.Name == "ix_orders_unnoted_customer_id"));
        orders.Indexes.Add(new SchemaIndex("ix_orders_unnoted_customer_id", ["customer_id"], false, "note IS NOT NULL"));

        var items = new SchemaComparer().Compare(model, live);

        Assert.Single(items, i => i.Kind == DriftKind.IndexDefinitionMismatch);
        Assert.Contains(items, i => i is { Kind: DriftKind.IndexDefinitionMismatch, ObjectPath: "public.orders.ix_orders_unnoted_customer_id", Severity: DriftSeverity.Warning });
    }

    [Fact]
    public void SqlServer_Build_FormatsTypesFromSysColumns()
    {
        var schema = new SqlServerSchemaReader().Build(Fixture("sqlserver-catalog.json"));

        var customers = schema.FindTable("dbo", "Customers")!;
        Assert.Equal("nvarchar(200)", customers.FindColumn("Email")!.StoreType);
        Assert.Equal("nvarchar(max)", customers.FindColumn("Bio")!.StoreType);
        Assert.Equal("datetime2", customers.FindColumn("CreatedAt")!.StoreType);
        var orders = schema.FindTable(null, "Orders")!;
        Assert.Equal("decimal(18,4)", orders.FindColumn("Total")!.StoreType);
        Assert.Equal("varchar(20)", orders.FindColumn("Code")!.StoreType);
        Assert.Equal("datetime2(0)", orders.FindColumn("ShippedAt")!.StoreType);
        Assert.Single(orders.Indexes);
    }

    [Fact]
    public void SqlServer_Compare_MatchesEfStoreTypesAndWrappedDefaults()
    {
        var model = new SchemaModel(SqlDialect.SqlServer);
        var customers = model.AddTable(null, "Customers");
        customers.Columns.Add(new SchemaColumn("Id", "int", false, null));
        customers.Columns.Add(new SchemaColumn("Email", "nvarchar(200)", false, null));
        customers.Columns.Add(new SchemaColumn("Bio", "nvarchar(max)", true, null));
        customers.Columns.Add(new SchemaColumn("IsActive", "bit", false, "CAST(1 AS bit)"));
        customers.Columns.Add(new SchemaColumn("CreatedAt", "datetime2", false, "GETUTCDATE()"));
        customers.Indexes.Add(new SchemaIndex("IX_Customers_Email", ["Email"], true));
        var orders = model.AddTable(null, "Orders");
        orders.Columns.Add(new SchemaColumn("Id", "int", false, null));
        orders.Columns.Add(new SchemaColumn("CustomerId", "int", false, null));
        orders.Columns.Add(new SchemaColumn("Total", "decimal(18,2)", false, null));
        orders.Columns.Add(new SchemaColumn("Code", "varchar(20)", false, null));
        orders.Columns.Add(new SchemaColumn("ShippedAt", "datetime2(0)", true, null));
        orders.Indexes.Add(new SchemaIndex("IX_Orders_CustomerId", ["CustomerId"], false));
        orders.Indexes.Add(new SchemaIndex("IX_Orders_Code", ["Code"], true));

        var items = new SchemaComparer().Compare(model, new SqlServerSchemaReader().Build(Fixture("sqlserver-catalog.json")));

        Assert.Equal(3, items.Count);
        Assert.Contains(items, i => i is { Kind: DriftKind.ColumnTypeMismatch, ObjectPath: "dbo.Orders.Total", Expected: "decimal(18,2)", Actual: "decimal(18,4)" });
        Assert.Contains(items, i => i is { Kind: DriftKind.MissingIndex, ObjectPath: "dbo.Orders.IX_Orders_Code", Severity: DriftSeverity.Error });
        Assert.Contains(items, i => i is { Kind: DriftKind.ExtraTable, ObjectPath: "sales.Invoices" });
    }

    [Fact]
    public void CatalogDump_RoundTripsThroughJson()
    {
        var dump = Fixture("sqlserver-catalog.json");

        var copy = CatalogDump.FromJson(dump.ToJson());

        Assert.Equal(SqlDialect.SqlServer, copy.Dialect);
        Assert.Equal(dump.Columns.Count, copy.Columns.Count);
        Assert.Equal(dump.Indexes[1].Columns, copy.Indexes[1].Columns);
        Assert.Equal(dump.Columns[2], copy.Columns[2]);
    }
}
