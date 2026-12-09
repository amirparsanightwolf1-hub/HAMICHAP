using System.Security.Claims;
using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Customers;
using HamiChap_MES_ERP.Models.Inventory;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Production.Quality;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;
using HamiChap_MES_ERP.Models.Shared;
using HamiChap_MES_ERP.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class SqlAcceptance
{
    private sealed class Factory(IServiceProvider services) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext()
            => services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext();
        public Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private static ServiceProvider CreateApplicationServices(string connection)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(connection));
        services.AddIdentityCore<ApplicationUser>(IdentityConfiguration.Configure)
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        return services.BuildServiceProvider();
    }
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("SQL acceptance FAILED: " + label);
        Console.WriteLine("SQL PASS: " + label);
    }
    private static async Task Reject(Func<Task> action, string label)
    {
        try { await action(); }
        catch (InvalidOperationException) { Check(true, label); return; }
        throw new Exception("SQL acceptance FAILED (accepted invalid action): " + label);
    }

    public static async Task RunAsync(string connection)
    {
        // Never run this test against application or customer data.
        var cs = new SqlConnectionStringBuilder(connection);
        if (cs.InitialCatalog != "ContractProcessingChecks" ||
            !(cs.DataSource == "127.0.0.1,1433" || cs.DataSource == "localhost,1433"))
            throw new InvalidOperationException("SQL acceptance requires the disposable localhost ContractProcessingChecks database.");
        var server = new SqlConnectionStringBuilder(connection) { InitialCatalog = "master" };
        for (var attempt = 0; ; attempt++)
        {
            try { await using var ready = new SqlConnection(server.ConnectionString); await ready.OpenAsync(); break; }
            catch (SqlException) when (attempt < 29) { await Task.Delay(2000); }
        }
        using var applicationServices = CreateApplicationServices(connection);
        var factory = new Factory(applicationServices);
        await using var db = factory.CreateDbContext();
        if (await db.Database.CanConnectAsync())
            throw new InvalidOperationException("Disposable SQL test database already exists; use a fresh server.");
        await db.Database.MigrateAsync();
        Check(!(await db.Database.GetPendingMigrationsAsync()).Any(), "all migrations applied to fresh SQL Server");

        var employee = new ApplicationUser { Id = "ci-admin", UserName = "ci-admin", NormalizedUserName = "CI-ADMIN", EmployeeNumber = "CI-001", IsActive = true };
        var role = new IdentityRole { Id = "ci-admin-role", Name = "Administrator", NormalizedName = "ADMINISTRATOR" };
        db.Users.Add(employee); db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = employee.Id, RoleId = role.Id });
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, employee.Id) }, "ci"));
        var permissions = new PermissionService(factory);
        var warehouse = new WarehouseRequestService(factory, permissions);
        var settlement = new MaterialSettlementService(factory, warehouse);
        var a = new Customer { Code = "CI-A", Name = "Customer A" };
        var b = new Customer { Code = "CI-B", Name = "Customer B" };
        var category = new ItemCategory { Name = "CI materials" };
        var sheet = new Unit { Name = "CI sheet", Symbol = "sheet" };
        var kg = new Unit { Name = "CI kilogram", Symbol = "kg" };
        db.AddRange(a, b, category, sheet, kg); await db.SaveChangesAsync();
        var paper = new Item { Code = "CI-PAPER", Name = "Paper", CategoryId = category.Id, UnitId = sheet.Id, IsRawMaterial = true, RequiresLotTracking = true };
        var ink = new Item { Code = "CI-INK", Name = "Ink", CategoryId = category.Id, UnitId = kg.Id, IsRawMaterial = true };
        var output = new Item { Code = "CI-OUTPUT", Name = "Printed sheets", CategoryId = category.Id, UnitId = sheet.Id, IsFinishedProduct = true };
        var raw = new InventoryLocation { Code = "CI-RAW", Name = "Warehouse", Type = InventoryLocationType.Warehouse };
        var finished = new InventoryLocation { Code = "CI-FG", Name = "Finished goods", Type = InventoryLocationType.FinishedGoods };
        var waste = new InventoryLocation { Code = "CI-WASTE", Name = "Waste", Type = InventoryLocationType.Waste };
        var supplier = new InventoryLocation { Code = "CI-SUP", Name = "Supplier", Type = InventoryLocationType.Supplier };
        var customerA = new InventoryLocation { Code = "CI-CUST-A", Name = "Customer A external", Type = InventoryLocationType.Customer, CustomerId = a.Id };
        var customerB = new InventoryLocation { Code = "CI-CUST-B", Name = "Customer B external", Type = InventoryLocationType.Customer, CustomerId = b.Id };
        db.AddRange(paper, ink, output, raw, finished, waste, supplier, customerA, customerB); await db.SaveChangesAsync();
        async Task Post(InventoryDocumentType type, int from, int to, int item, int unit, decimal qty, int? owner, string? lot)
        {
            await using var ctx = factory.CreateDbContext();
            var doc = new InventoryDocument { DocumentNumber = await new NumberSeriesService(ctx).GetNextNumberAsync(InventoryDocumentNumbering.SeriesFor(type)),
                DocumentType = type, FromLocationId = from, ToLocationId = to, UserId = employee.Id,
                Lines = [new InventoryDocumentLine { ItemId = item, UnitId = unit, Quantity = qty, CustomerId = owner, LotNumber = lot }] };
            ctx.InventoryDocuments.Add(doc); await ctx.SaveChangesAsync();
            await new InventoryPostingService(ctx).PostAsync(doc.Id, employee.Id);
        }
        async Task<decimal> Stock(int item, int location, int? owner)
        {
            await using var ctx = factory.CreateDbContext();
            return await ctx.InventoryBalances.Where(x => x.ItemId == item && x.InventoryLocationId == location && x.CustomerId == owner)
                .SumAsync(x => (decimal?)x.OnHandQuantity) ?? 0m;
        }
        await Post(InventoryDocumentType.CustomerReceipt, customerA.Id, raw.Id, paper.Id, sheet.Id, 10500, a.Id, "CI-PAPER-A");
        await Post(InventoryDocumentType.CustomerReceipt, customerB.Id, raw.Id, paper.Id, sheet.Id, 5000, b.Id, "CI-PAPER-B");
        await Post(InventoryDocumentType.GoodsReceipt, supplier.Id, raw.Id, ink.Id, kg.Id, 20, null, null);
        var request = new SalesRequest { RequestNumber = "CI-JOB", CustomerId = a.Id, CreatedByUserId = employee.Id };
        db.SalesRequests.Add(request); await db.SaveChangesAsync();
        var service = await db.BillableServices.SingleAsync(x => x.Code == "PRINT");
        var quote = new Quotation { QuotationNumber = "CI-QT", CustomerId = a.Id, SalesRequestId = request.Id,
            Status = QuotationStatus.Accepted, CurrencyCode = "IRR", QuotationType = QuotationType.Informal,
            Lines = [new QuotationLine { ItemId = output.Id, SourceRequestId = request.Id, Quantity = 10000, UnitPrice = 100,
                VatRate = 10, TaxItemCode = "CI-ONLY", BillableServiceId = service.Id, ServiceDescription = "Printing service" }] };
        quote.FinalAmount = InvoiceVat.Gross(quote);
        db.Quotations.Add(quote); await db.SaveChangesAsync();
        var order = new SalesOrder { OrderNumber = "CI-SO", QuotationId = quote.Id, CustomerId = a.Id,
            Lines = [new SalesOrderLine { ItemId = output.Id, UnitId = sheet.Id, Quantity = 10000, UnitPrice = 100,
                QuotationLineId = quote.Lines.Single().Id, BillableServiceId = service.Id, ServiceDescription = "Printing service" }] };
        db.SalesOrders.Add(order); await db.SaveChangesAsync();
        var production = new ProductionOrder { OrderNumber = "CI-PO", SalesOrderId = order.Id, Status = ProductionOrderStatus.InProduction,
            Lines = [new ProductionOrderLine { ItemId = output.Id, UnitId = sheet.Id, PlannedQuantity = 10000 }] };
        db.ProductionOrders.Add(production); await db.SaveChangesAsync();
        var op = new ProductionOperation { ProductionOrderId = production.Id, Name = "Print", Status = ProductionOperationStatus.Running, Sequence = 1 };
        db.ProductionOperations.Add(op); await db.SaveChangesAsync();
        var mr = new ProductionMaterialRequest { ProductionOrderId = production.Id, ProductionOperationId = op.Id, RequestedByUserId = employee.Id,
            Lines = [new ProductionMaterialRequestLine { ItemId = paper.Id, UnitId = sheet.Id, Quantity = 10400 },
                     new ProductionMaterialRequestLine { ItemId = ink.Id, UnitId = kg.Id, Quantity = 6 }] };
        db.ProductionMaterialRequests.Add(mr); await db.SaveChangesAsync();
        var choice = mr.Lines.ToDictionary(x => x.Id, x => x.ItemId == paper.Id);
        var wrong = mr.Lines.ToDictionary(x => x.Id, x => false);
        await Reject(async () => { await warehouse.IssueAsync(mr.Id, wrong, user); }, "cannot substitute company stock for customer stock");
        await warehouse.IssueAsync(mr.Id, choice, user);
        Check(await Stock(paper.Id, raw.Id, a.Id) == 100 && await Stock(paper.Id, raw.Id, b.Id) == 5000, "allocation isolates stock owners");
        await using (var ctx = factory.CreateDbContext())
        {
            var issues = await ctx.InventoryDocumentLines.Include(x => x.InventoryDocument).Where(x =>
                x.InventoryDocument.ProductionOrderId == production.Id && x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionIssue).ToListAsync();
            Check(issues.Count == 2 && !await ctx.ProductionMaterialConsumptions.AnyAsync(x => x.ProductionOrderId == production.Id), "issue is not consumption");
            await settlement.SettleAsync(issues.Single(x => x.ItemId == paper.Id).Id, 10300, 100, user);
            await settlement.SettleAsync(issues.Single(x => x.ItemId == ink.Id).Id, 4.8m, 1.2m, user);
        }
        Check(await Stock(paper.Id, raw.Id, a.Id) == 200 && await Stock(ink.Id, raw.Id, null) == 15.2m, "actual use and returns reconcile");
        await using (var ctx = factory.CreateDbContext())
        {
            var operation = await ctx.ProductionOperations.SingleAsync(x => x.Id == op.Id);
            operation.Status = ProductionOperationStatus.Completed;
            ctx.ProductionOperationEvents.AddRange(
                new ProductionOperationEvent { ProductionOperationId = op.Id, EventType = "Started", OperatorUserId = employee.Id, OccurredAtUtc = DateTime.UtcNow.AddHours(-1) },
                new ProductionOperationEvent { ProductionOperationId = op.Id, EventType = "Finished", OperatorUserId = employee.Id, OccurredAtUtc = DateTime.UtcNow });
            await ctx.SaveChangesAsync();
            var qc = new QualityInspection { ProductionOrderId = production.Id, ItemId = output.Id, InspectedQuantity = 10300,
                AcceptedQuantity = 10000, RejectedQuantity = 300, Status = QualityInspectionStatus.PartiallyPassed, InspectorUserId = employee.Id };
            ctx.QualityInspections.Add(qc); await ctx.SaveChangesAsync();
            var floor = await ctx.InventoryLocations.SingleAsync(x => x.Code == JobWorkLocation.Code(production.Id));
            var quality = new ProductionQualityPostingService(factory, permissions);
            await quality.PostQualityResultAsync(qc.Id, floor.Id, finished.Id, waste.Id, 0, user);
            await quality.PostQualityResultAsync(qc.Id, floor.Id, finished.Id, waste.Id, 0, user);
        }
        Check(await Stock(output.Id, finished.Id, a.Id) == 10000 && await Stock(output.Id, waste.Id, a.Id) == 300 &&
            await Stock(output.Id, finished.Id, null) == 0, "QC creates customer-owned batches once");
        var seller = new TaxSellerProfile("IR", "IRR", "CI only", "CI", "CI", "CI", "CI", "CI", "CI");
        async Task<long> Prepare(decimal quantity)
        {
            await using var ctx = factory.CreateDbContext();
            var numbering = new NumberSeriesService(ctx);
            var invoices = new SalesInvoiceService(ctx, numbering);
            var delivery = await new SalesDeliveryService(ctx, new InventoryPostingService(ctx), numbering, invoices)
                .CreateDeliveryAsync(order.Id, finished.Id, customerA.Id, employee.Id,
                    [new SalesDeliveryLineRequest { SalesOrderLineId = order.Lines.Single().Id, Quantity = quantity }]);
            await using var tx = await ctx.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var invoice = await invoices.CreateForDeliveryAsync(delivery.Id, employee.Id, SalesInvoiceType.Informal, seller);
            Check(invoice.Lines.Single().TaxItemName == "Printing service", "invoice bills service rather than goods");
            await tx.CommitAsync(); return delivery.Id;
        }
        var first = await Prepare(6000);
        var second = await Prepare(4000);
        await Reject(async () => { await Prepare(1); }, "other invoices hold the batch");
        var payment = new ShipmentPaymentService(factory, permissions, new ConfigurationBuilder().Build());
        await Reject(() => payment.DispatchAsync(first, user), "unpaid dispatch rejected");
        async Task PayAndDispatch(long id)
        {
            await using var ctx = factory.CreateDbContext();
            var invoiceId = await ctx.SalesInvoices.Where(x => x.SalesDeliveryId == id).Select(x => x.Id).SingleAsync();
            await payment.ConfirmPaymentAsync(invoiceId, "CI test payment", user);
            await payment.DispatchAsync(id, user);
        }
        await PayAndDispatch(first);
        Check(await Stock(output.Id, finished.Id, a.Id) == 4000 && await Stock(output.Id, customerA.Id, a.Id) == 6000, "partial dispatch preserves customer owner");
        await PayAndDispatch(second);
        Check(await Stock(output.Id, finished.Id, a.Id) == 0 && await Stock(output.Id, customerA.Id, a.Id) == 10000, "full dispatch reconciles");
        await Post(InventoryDocumentType.CustomerReturn, raw.Id, customerA.Id, paper.Id, sheet.Id, 200, a.Id, "CI-PAPER-A");
        Check(await Stock(paper.Id, raw.Id, a.Id) == 0 && await Stock(paper.Id, raw.Id, b.Id) == 5000, "unused material return decreases only owner stock");
        var cost = new JobCostingService(factory, permissions);
        var report = await cost.ReadAsync(order.Id, user);
        Check(report.Rows.Count(x => x.Kind == "Material") == 1 && report.CustomerMaterials.Single().Quantity == 10300 &&
            report.DirectContribution == null, "costing excludes customer acquisition and missing rates");
        foreach (var row in report.Rows)
            await cost.SaveAsync(order.Id, row.Kind, row.SourceId, row.Latest?.Id, row.FixedQuantity ?? 1m, 100m, "CI documented rate", user);
        report = await cost.ReadAsync(order.Id, user);
        Check(report.MissingCosts == 0 && report.InvoicedNet == 1000000m && report.DirectContribution.HasValue, "completed direct contribution");

        // Recreate the latest main-branch schema in a second disposable database,
        // insert representative Identity data, then upgrade it through feature migrations.
        // Keep this database on the same guarded local SQL Server as the fresh test above.
        var upgradeConnection = new SqlConnectionStringBuilder(connection)
        {
            InitialCatalog = "ContractProcessingUpgradeChecks"
        }.ConnectionString;
        using (var upgradeServices = CreateApplicationServices(upgradeConnection))
        await using (var upgrade = upgradeServices.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext())
        {
            if (await upgrade.Database.CanConnectAsync())
                throw new InvalidOperationException("Disposable SQL upgrade test database already exists; use a fresh server.");
            await upgrade.Database.MigrateAsync("20261125100000_AddSellerCompanies");
            upgrade.Users.Add(new ApplicationUser
            {
                Id = "ci-upgrade-user",
                UserName = "ci-upgrade-user",
                NormalizedUserName = "CI-UPGRADE-USER",
                EmployeeNumber = "CI-UPGRADE",
                IsActive = true
            });
            await upgrade.SaveChangesAsync();
            await upgrade.Database.MigrateAsync();
            Check(!(await upgrade.Database.GetPendingMigrationsAsync()).Any(), "main-schema upgrade applies every feature migration");
            Check(await upgrade.Users.AnyAsync(x => x.Id == "ci-upgrade-user"), "main-schema upgrade preserves existing Identity rows");
        }
    }
}
