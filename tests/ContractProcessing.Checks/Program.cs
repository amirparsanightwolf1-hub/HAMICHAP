using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;
using HamiChap_MES_ERP.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static HamiChap_MES_ERP.Services.WarehouseRequestService;

int checks = 0;
void Check(bool value, string label)
{
    if (!value) throw new Exception("FAILED: " + label);
    checks++;
    Console.WriteLine("PASS: " + label);
}
void Reject(Action action, string label)
{
    try { action(); }
    catch (InvalidOperationException) { Check(true, label); return; }
    throw new Exception("FAILED (accepted invalid input): " + label);
}
var hybridFinishes = SheetFinishChoices.All.Where(f => f.Value.StartsWith("Hybrid", StringComparison.Ordinal)).ToArray();
Check(hybridFinishes.Select(f => f.Value).SequenceEqual(["Hybrid Fine", "Hybrid Medium", "Hybrid Coarse"]),
    "Sheet editor offers three graded hybrid finishes");
foreach (var varnish in new[] { "Opaque varnish", "Clear varnish" })
{
    var choices = SheetFinishChoices.All.Where(f => f.Value.StartsWith(varnish, StringComparison.Ordinal));
    Check(choices.Select(f => f.Value).SequenceEqual([$"{varnish} Iranian", $"{varnish} Foreign"]) &&
          SheetFinishChoices.LegacyLocalizationKey(varnish) != null,
        $"{varnish} offers both origins and preserves older requests");
}
foreach (var finish in SheetFinishChoices.All.Select(f => f.Value).Concat(["Hybrid", "Opaque varnish", "Clear varnish"]))
{
    var json = System.Text.Json.JsonSerializer.Serialize(new { FinishType = finish });
    Check(SheetFinishChoices.LocalizationKey(finish) != null &&
          ProductionJobRouting.FromJob(SalesJobType.Sheet, json).Any(stage => stage.Name == "HEIDELBERG | Cylinder coating"),
        $"{finish} has a label and routes to cylinder coating");
}

foreach (var method in new[] { "Water", "Thermal" })
{
    var films = SheetCellophane.All.Where(x => x.Base == method).ToArray();
    Check(films.Select(x => x.Finish).SequenceEqual(["Opaque", "Clear", "Metallic"]),
        $"{method} cellophane offers all three finishes");
    foreach (var film in films)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new SheetJobSpecification { SelectedServices = [film.Service] });
        Check(SheetCellophane.Find(film.Service) == film && ProductionJobRouting.FromJob(SalesJobType.Sheet, json)
            .Any(stage => stage.Name == $"WENCHUN | {film.Service}"), $"{method} {film.Finish} routes to lamination");
    }
}

var gluedBox = new SheetJobSpecification
{
    SelectedServices = [SheetGluing.Service],
    FinishingDetails = { [SheetGluing.Service] = new() { ["GluingMethod"] = "Manual" } }
};
Check(SheetGluing.ReadType(gluedBox.FinishingDetails) is null, "Legacy gluing method does not imply a box type");
foreach (var type in new[] { "LockBottom", "EdgeGluing" })
{
    SheetGluing.SetType(gluedBox, type);
    var json = System.Text.Json.JsonSerializer.Serialize(gluedBox);
    var restored = System.Text.Json.JsonSerializer.Deserialize<SheetJobSpecification>(json)!;
    Check(SheetGluing.ReadType(restored.FinishingDetails) == type &&
          restored.FinishingDetails[SheetGluing.Service]["GluingMethod"] == "Machine" &&
          ProductionJobRouting.FromJob(SalesJobType.Sheet, json).Count(stage => stage.MachineCodes.Contains("FOLDER-GLUER")) == 1,
          $"{type} saves as machine gluing and routes to the folder-gluer");
}

var packed = new SheetJobSpecification { SelectedServices = [SheetJobSpecification.PackagingService] };
const string packingNotes = "Wrap 50 per bundle.\nهر کارتن ۱۰ بسته";
packed.PackagingInstructions = packingNotes;
var packedJson = System.Text.Json.JsonSerializer.Serialize(packed);
var restoredPack = System.Text.Json.JsonSerializer.Deserialize<SheetJobSpecification>(packedJson)!;
Check(restoredPack.PackagingInstructions == packingNotes &&
      ProductionJobRouting.FromJob(SalesJobType.Sheet, packedJson).Any(stage => stage.MachineCodes.Contains("POLAR")),
      "Sheet packaging preserves multiline instructions and cutting route");
restoredPack.PackagingInstructions = "   ";
Check(restoredPack.PackagingInstructions == "" && !restoredPack.FinishingDetails.ContainsKey(SheetJobSpecification.PackagingService)
      && restoredPack.SelectedServices.Contains(SheetJobSpecification.PackagingService), "Clear instructions without removing packaging");

foreach (var family in new[] { "Paper", "PVC", "Metallic", "Other" })
{
    var sheet = new SheetJobSpecification { MaterialFamily = family, PaperType = "Grade 01", MaterialThicknessMicron = 82.5m,
        PrintRunSheets = 100, BeforeCutLengthCm = 50, BeforeCutWidthCm = 40 };
    var roll = new RollJobSpecification { MaterialFamily = family, PaperType = "Grade 02", MaterialThicknessMicron = 55 };
    ((IPrintMaterial)roll).Grammage = 90;
    var sheetCopy = System.Text.Json.JsonSerializer.Deserialize<SheetJobSpecification>(System.Text.Json.JsonSerializer.Serialize(sheet))!;
    var rollCopy = System.Text.Json.JsonSerializer.Deserialize<RollJobSpecification>(System.Text.Json.JsonSerializer.Serialize(roll))!;
    sheetCopy.MaterialPlan.Calculate(sheetCopy);
    Check(sheetCopy.MaterialFamily == family && sheetCopy.PaperType == "Grade 01" && sheetCopy.MaterialThicknessMicron == 82.5m &&
          sheetCopy.MaterialPlan.AreaSquareMetres > 0 && sheetCopy.MaterialPlan.WeightKg is null &&
          rollCopy.MaterialFamily == family && rollCopy.PaperType == "Grade 02" && rollCopy.MaterialThicknessMicron == 55 &&
          rollCopy.MaterialPlan.RollGrammage == 90, $"{family} stock saves on sheets and rolls with thickness separate from weight");
}
var oldStock = System.Text.Json.JsonSerializer.Deserialize<SheetJobSpecification>("""{"PaperType":"گلاسه","Grammage":150}""")!;
Check(oldStock.PaperType == "گلاسه" && oldStock.Grammage == 150 && oldStock.MaterialFamily is null, "Legacy paper stock stays intact");

var sheetDies = new SheetJobSpecification { DieMoldCount = 3, ToolingProviders = { ["قالب"] = "Customer" } };
var rollDies = new RollJobSpecification { DieMoldCount = 2, ToolingProviders = { ["قالب روتاری"] = "Factory" } };
var savedSheetDies = System.Text.Json.JsonSerializer.Deserialize<SheetJobSpecification>(System.Text.Json.JsonSerializer.Serialize(sheetDies))!;
var savedRollDies = System.Text.Json.JsonSerializer.Deserialize<RollJobSpecification>(System.Text.Json.JsonSerializer.Serialize(rollDies))!;
Check(savedSheetDies.DieMoldCount == 3 && savedSheetDies.ToolingProviders["قالب"] == "Customer" &&
      savedRollDies.DieMoldCount == 2 && savedRollDies.ToolingProviders["قالب روتاری"] == "Factory",
      "Die quantities and suppliers survive sheet and roll job serialization");
Check(oldStock.DieMoldCount is null && !System.Text.Json.JsonSerializer.Serialize(oldStock).Contains("DieMoldCount"),
      "Legacy jobs keep an unspecified mold count");

var coatedRed = PantoneCatalog.Find("186");
Check(coatedRed is { Code: "PANTONE 186 C", Hex: "#C8102E" } &&
      PantoneCatalog.Find("Pantone 186c") == coatedRed && PantoneCatalog.Find("۱۸۶") == coatedRed, "Coated reference and shorthand agree");
Check(PantoneCatalog.Closest("#C8112F") == coatedRed, "Nearby screen red matches 186 C");
Check(PantoneCatalog.Closest("#D2515E", true) == PantoneCatalog.Find("186 U") &&
      PantoneCatalog.Closest("#C8102E", true).Code.EndsWith(" U"), "Stock limits nearest matches");
Check(PantoneCatalog.Find("Reflex Blue", true)?.Code == "PANTONE REFLEX BLUE U" &&
      PantoneCatalog.Find("Not a code") is null, "Named inks and unknown codes");
var savedInks = new SheetJobSpecification
{
    FrontPantoneSwatches = [new() { Kind = SpotInk.Pantone, Code = coatedRed!.Code, Hex = coatedRed.Hex },
        new() { Kind = SpotInk.Gold, Code = "Gold", Hex = "#C9A242" }],
    BackPantoneColors = "300 U, Black C",
    MixedBackColors = "Original note"
};
savedInks.FrontPantoneSwatches[0].EnsureCmyk();
var restoredInks = System.Text.Json.JsonSerializer.Deserialize<SheetJobSpecification>(
    System.Text.Json.JsonSerializer.Serialize(savedInks))!;
restoredInks.LoadSpotColors();
Check(restoredInks.FrontPantoneSwatches is [{ SafeHex: "#C8102E", Code: "PANTONE 186 C" }, { Kind: SpotInk.Gold }],
    "Exact swatch and metallic ink survive CMYK conversion and save");
Check(restoredInks.BackPantoneSwatches is [{ Code: "300 U", SafeHex: "#006EB6" }, { Code: "Black C" }] &&
    restoredInks.MixedBackColors == "Original note", "Legacy back references and instructions stay separate");
Check(new RollPantoneColor { Cyan = 100, Magenta = 0, Yellow = 0, Black = 0 }.SafeHex == "#00FFFF",
    "Existing CMYK previews are preserved");

var lines = new MaterialLine[]
{
    new(1, 1, 1, "Paper", "sheet", 10400, 1000, 10500, "", null),
    new(2, 2, 2, "Ink", "kg", 6, 20, 0, "", null)
};
var request = new RequestRow(1, 101, "PO-101", "A", "Job", "Job", "Print", "Operator",
    DateTime.UtcNow, Requested, false, lines);
Check(!request.CanIssue(new Dictionary<long, bool>()), "Warehouse must explicitly choose owner");
Check(!request.CanIssue(new Dictionary<long, bool> { [1] = true }), "Incomplete owner selection rejected");
Check(!request.CanIssue(new Dictionary<long, bool> { [1] = false, [2] = false }), "No customer stock substitution for company shortage");
Check(!request.CanIssue(new Dictionary<long, bool> { [1] = true, [2] = true }), "No company stock substitution for customer shortage");
Check(request.CanIssue(new Dictionary<long, bool> { [1] = true, [2] = false }), "Mixed-owner request valid");
Check(!(request with { Closed = true }).CanIssue(new Dictionary<long, bool> { [1] = true, [2] = false }), "Closed request cannot issue");
var duplicate = request with { Lines = new MaterialLine[] { lines[0], lines[0] with { Id = 3, Required = 200 } } };
Check(!duplicate.CanIssue(new Dictionary<long, bool> { [1] = true, [3] = true }), "Combined lines cannot exceed stock");
var quote = new QuotationLine { Quantity = 3, UnitPrice = 101, VatRate = 10 };
Reject(() => ServiceBilling.ValidateSnapshot(quote, true), "New quote requires service");
ServiceBilling.ValidateSnapshot(quote, false);
quote.BillableServiceId = 1; quote.ServiceDescription = "Printing";
ServiceBilling.ValidateSnapshot(quote, true);
Check(true, "Valid service snapshot");
var parts = Enumerable.Range(0, 3).Select(i => InvoiceVat.Allocate(quote, i, 1, "IRR")).ToArray();
Check(parts.Sum(x => x.Net) == InvoiceVat.Net(quote, "IRR") && parts.Sum(x => x.Vat) == InvoiceVat.Tax(quote, "IRR"), "Partial invoice rounding reconciles");
var day = new DateTime(2026, 11, 28, 8, 0, 0, DateTimeKind.Utc);
ProductionOperationEvent Event(long id, string type, int minute) => new() { Id = id, EventType = type, OccurredAtUtc = day.AddMinutes(minute) };
Check(JobCostingService.RecordedHours(new[] { Event(1,"Started",0), Event(2,"Paused",60), Event(3,"Resumed",90), Event(4,"Finished",120) }) == 1.5m, "Machine hours exclude pause");
Check(JobCostingService.RecordedHours(new[] { Event(1,"Started",0) }) == null, "Open interval not counted as completed cost");
Check(JobCostingService.RecordedHours(new[] { Event(1,"Resumed",0), Event(2,"Finished",60) }) == null, "Invalid interval rejected");
var row = new JobCostingService.CostRow("Material", 1, "PO-101", "Ink", "kg", 4.8m, null, Array.Empty<JobCostRevision>());
Check(!row.Current("IRR"), "Missing cost not zero");
var revision = new JobCostRevision { Quantity = 4.8m, Currency = "IRR", Amount = 4800 };
Check((row with { Latest = revision }).Current("IRR"), "Current consumption cost accepted");
Check(!(row with { Latest = revision, FixedQuantity = 5m }).Current("IRR"), "Stale consumption quantity rejected");
Check(!(row with { Latest = revision }).Current("USD"), "Currency mismatch rejected");
var checkServices = new ServiceCollection();
checkServices.AddLogging();
checkServices.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer("Server=localhost;Database=ContractProcessingChecks;Integrated Security=true;TrustServerCertificate=true"));
checkServices.AddIdentityCore<ApplicationUser>(IdentityConfiguration.Configure)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>();
using var checkProvider = checkServices.BuildServiceProvider();
using var db = checkProvider.GetRequiredService<ApplicationDbContext>();
{
    var start = new DateTime(2030, 6, 1, 12, 30, 0);
    var order = new ProductionOrder { PlannedStartDate = start, PlannedEndDate = start.AddHours(3) };
    var press = new ProductionOperation { Id = 101, Name = "NILPETER | Printing", Sequence = 1, PlannedHours = .5m };
    var film = new ProductionOperation { Id = 102, Name = "WENCHUN | Lamination", Sequence = 2, PlannedHours = .5m };
    Machine[] machines = [
        new() { Id = 1, Code = "NILPETER-1" }, new() { Id = 2, Code = "NILPETER-2" },
        new() { Id = 3, Code = "WENCHUN" }
    ];
    bool Plan(int busy, out List<ProductionAutomaticScheduler.Placement> placements) =>
        ProductionAutomaticScheduler.TryBuild(order, [film, press], machines,
            [new(busy, start, start.AddMinutes(15))], ProductionAutomaticScheduler.IsCompatible,
            out placements, out _);
    Check(Plan(1, out var first) && first[0].MachineId == 2 && first[0].Start == start &&
          first[1].MachineId == 3 && first[1].Start == start.Date.AddHours(14),
          "Automatic allocation follows operation sequence, skips lunch and picks the available press");
    ProductionAutomaticScheduler.ApplyPlacements(db, [press, film], first);
    Check(db.ProductionSchedules.Local.Count == 2 && press.WorkCenterId is null &&
          Plan(2, out var second) && second[0].MachineId == 1,
          "An automatic booking allows a different machine on replan");
    db.ChangeTracker.Clear();
    press.WorkCenter = new ProductionWorkCenter { Code = "MC-NILPETER-2" };
    Check(Plan(2, out var pinned) && pinned[0].MachineId == 2 && pinned[0].Start == start.AddMinutes(15),
          "An explicit machine choice survives a replan");
    machines[2].IsActive = false;
    Check(!Plan(1, out var incomplete) && incomplete.Count == 0,
          "An unavailable downstream machine prevents a partial allocation");
    film.IsOutsourced = true;
    Check(Plan(1, out var external) && external[1].MachineId is null && external[1].Start >= external[0].End,
          "External operations retain their place without reserving equipment");
}
var migrations = db.Database.GetMigrations().ToArray();
Check(migrations.Contains("20261128193000_AddCustomerMaterialRequestSource"), "Material source migration discovered");
Check(migrations.Contains("20261128200000_AddBillableServices"), "Service catalog migration discovered");
Check(migrations.Contains("20261128210000_AddJobCostRevisions"), "Costing migration discovered");
var script = db.GetService<IMigrator>().GenerateScript("20261125100000_AddSellerCompanies", migrations.Last(), MigrationsSqlGenerationOptions.Idempotent);
Check(script.Contains("UseCustomerStock") && script.Contains("BillableServices") && script.Contains("JobCostRevisions"), "Upgrade SQL generated");
Console.WriteLine($"{checks} contract-processing checks passed. No SQL Server database was modified.");

// Use the same Identity options and DI construction as Program.cs when comparing
// the migration snapshot with the current model.
var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
var initializedSnapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot, designTime: true);
var designModel = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(initializedSnapshot.GetRelationalModel(), designModel.GetRelationalModel());
Check(differences.Count == 0, "Migration snapshot matches the application Identity model");

var sql = Environment.GetEnvironmentVariable("CONTRACT_TEST_SQL");
if (!string.IsNullOrWhiteSpace(sql)) await SqlAcceptance.RunAsync(sql);
