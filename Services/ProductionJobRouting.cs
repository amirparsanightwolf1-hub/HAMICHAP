using System.Text.Json;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;

namespace HamiChap_MES_ERP.Services;

/// <summary>
/// Initial machine route inferred from fields saved by SheetJobEdit and RollJobEdit.
/// It is a suggestion, never a replacement for a Production Manager's edited stages.
/// The first token of every generated name retains its capability group for re-planning.
/// Unmapped finishing services deliberately remain unassigned for manager review.
/// </summary>
public static class ProductionJobRouting
{
    public sealed record SuggestedStage(string Name, string[] MachineCodes, int? RunMinutes = null);

    // Keep the existing starting estimate for non-press work and replace the press share
    // with setup, wash, the job-specific run estimate and any cleanup.
    public static int InitialMinutes(int defaultMinutes, IReadOnlyList<SuggestedStage> stages)
    {
        if (!stages.Any(s => PaperPrinting.FixedMinutes(s.Name) > 0)) return defaultMinutes;
        // Adding design or lithography must not reduce the estimates for other work.
        var production = stages.Where(s => s.Name is not (PaperPrinting.Design or PaperPrinting.Lithography)).ToArray();
        var prepress = stages.Where(s => s.Name is PaperPrinting.Design or PaperPrinting.Lithography)
            .Sum(s => s.RunMinutes.GetValueOrDefault());
        var shares = ProductionPlanningTime.AllocateOperationMinutes(Math.Max(defaultMinutes, production.Length),
            production.Select(_ => 1m).ToArray());
        return prepress + production.Select((s, i) => PaperPrinting.FixedMinutes(s.Name) + (s.RunMinutes ?? shares[i])).Sum();
    }

    public static int[] Allocate(int total, IReadOnlyList<SuggestedStage> stages)
    {
        var minutes = stages.Select(s => PaperPrinting.FixedMinutes(s.Name) + s.RunMinutes.GetValueOrDefault()).ToArray();
        var flexible = Enumerable.Range(0, stages.Count).Where(i => !stages[i].RunMinutes.HasValue).ToArray();
        var remaining = Math.Max(flexible.Length, total - minutes.Sum());
        var shares = ProductionPlanningTime.AllocateOperationMinutes(remaining, flexible.Select(_ => 1m).ToArray());
        for (var i = 0; i < flexible.Length; i++) minutes[flexible[i]] += shares[i];
        return minutes;
    }

    public static IReadOnlyList<SuggestedStage> PaperRoute(SalesRequest? request)
    {
        if (request?.JobType != SalesJobType.Sheet) return [];
        try
        {
            var route = FromJob(request.JobType, request.JobSpecificationJson);
            return route.Any(s => PaperPrinting.FixedMinutes(s.Name) > 0) ? route : [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Import on the schedule page reports unreadable specifications for review.
            return [];
        }
    }

    public static IReadOnlyList<SuggestedStage> FromJob(SalesJobType type, string? json)
    {
        if (String.IsNullOrWhiteSpace(json)) return Array.Empty<SuggestedStage>();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var stages = new List<SuggestedStage>();

        void Add(string name, params string[] machines)
        {
            if (!stages.Any(x => String.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                stages.Add(new SuggestedStage(name, machines));
        }

        if (type == SalesJobType.Sheet)
        {
            var sheet = JsonSerializer.Deserialize<SheetJobSpecification>(json) ?? new();
            var finish = ReadString(root, "FinishType");
            var coating = finish.Contains("varnish", StringComparison.OrdinalIgnoreCase) ||
                          finish.Contains("hybrid", StringComparison.OrdinalIgnoreCase);
            var services = sheet.SelectedServices ?? [];
            if (PaperPrinting.IsPaper(sheet))
            {
                var cut = sheet.RequiresSheetCut;
                var cutStage = sheet.PaperCutStage;
                var hasBack = !root.TryGetProperty("HasBackColors", out var back) || back.ValueKind != JsonValueKind.False;
                var clean = PaperPrinting.NeedsCleanup(sheet, finish, hasBack);

                if (sheet.DesignRequired)
                    stages.Add(new(PaperPrinting.Design, Candidates(PaperPrinting.Design), PaperPrinting.DesignMinutes));
                // Plate manufacture is separate from mounting and cutting plates at the press.
                if (ReadString(root, "PlateProvider") == "Press")
                {
                    var count = sheet.PrintingPlateCountOverride ?? (int.TryParse(sheet.Zinc, out var saved) ? saved : 0);
                    if (count > int.MaxValue / PaperPrinting.MinutesPerPlate)
                        throw new InvalidOperationException("Plate making duration exceeds the scheduling range.");
                    if (count > 0)
                        stages.Add(new(PaperPrinting.Lithography, Candidates(PaperPrinting.Lithography),
                            count * PaperPrinting.MinutesPerPlate));
                }

                if (cut && cutStage is not (PaperPrinting.BeforeLamination or PaperPrinting.AfterLamination))
                    Add("POLAR | Sheet cutting", "POLAR");

                // Varnish is inline. One continuous booking prevents another job from
                // taking the press between preparation, the run and cleanup.
                var print = PaperPrinting.OperationName(sheet.HasInspector, clean);
                stages.Add(new(print, Candidates(print), sheet.PaperPrintMinutes is > 0 ? sheet.PaperPrintMinutes : null));
                if (finish.Contains("hybrid", StringComparison.OrdinalIgnoreCase))
                    Add("HEIDELBERG | Cylinder coating", "HEIDELBERG");

                if (cut && cutStage == PaperPrinting.BeforeLamination)
                    Add("POLAR | Sheet cutting", "POLAR");
                foreach (var service in services.Where(IsLamination))
                    AddFinishing(service, true, Add);
                if (cut && cutStage == PaperPrinting.AfterLamination)
                    Add("POLAR | Sheet cutting", "POLAR");
                foreach (var service in services.Where(s => !IsLamination(s)))
                    AddFinishing(service, true, Add);
                if (!string.IsNullOrWhiteSpace(sheet.Die) && !services.Contains("قالب"))
                    Add("SBL | Die cutting", "SBL");
            }
            else
            {
                if (sheet.BeforeCutLengthCm.HasValue || sheet.BeforeCutWidthCm.HasValue ||
                    sheet.CutLengthCm.HasValue || sheet.CutWidthCm.HasValue)
                    Add("POLAR | Sheet cutting", "POLAR");
                Add("HEIDELBERG | Sheet offset printing", "HEIDELBERG");
                foreach (var service in services)
                    AddFinishing(service, true, Add);
                if (!String.IsNullOrWhiteSpace(sheet.Die))
                    Add("SBL | Die cutting", "SBL");
                if (coating)
                    Add("HEIDELBERG | Cylinder coating", "HEIDELBERG");
            }
            if (finish.Contains("screen", StringComparison.OrdinalIgnoreCase) ||
                finish.Contains("سیلک", StringComparison.OrdinalIgnoreCase))
                Add("SAKURAI | Screen printing", "SAKURAI");
        }
        else if (type == SalesJobType.Roll)
        {
            var roll = JsonSerializer.Deserialize<RollJobSpecification>(json) ?? new();
            Add("NILPETER | Roll offset / flexo printing", "NILPETER-1", "NILPETER-2");

            foreach (var service in roll.SelectedServices ?? new List<string>())
                AddFinishing(service, false, Add);
            if (roll.MachineGluing)
                Add("FOLDER-GLUER | Machine gluing", "FOLDER-GLUER");

            if (root.TryGetProperty("WorkflowFields", out var workflow) &&
                workflow.ValueKind == JsonValueKind.Object)
            {
                if (ReadBool(workflow, "Lamination"))
                    Add("WENCHUN | Roll lamination", "WENCHUN");
                if (ReadBool(workflow, "Die") || ReadBool(workflow, "DieCutSlitting"))
                    Add("REVIEW | Roll die cutting / slitting");
                if (ReadBool(workflow, "FoilStamping"))
                    Add("REVIEW | Roll foil stamping");
            }
        }
        return stages;
    }

    public static string[] Candidates(string operationName)
    {
        var prefix = (operationName ?? "").Split(" | ", 2, StringSplitOptions.None)[0]
            .Trim().ToUpperInvariant();
        return prefix switch
        {
            "DESIGN" or "LITHOGRAPHY" => [prefix],
            "POLAR" => new[] { "POLAR" },
            "HEIDELBERG" => new[] { "HEIDELBERG" },
            "NILPETER" => new[] { "NILPETER-1", "NILPETER-2" },
            "WENCHUN" => new[] { "WENCHUN" },
            "UV" => new[] { "TOPS-102", "HEIDELBERG" },
            "SAKURAI" => new[] { "SAKURAI" },
            "SBL" => new[] { "SBL" },
            "FOLDER-GLUER" => new[] { "FOLDER-GLUER" },
            _ => Array.Empty<string>()
        };
    }

    private static bool IsLamination(string service) =>
        !string.IsNullOrWhiteSpace(service) && (service.Contains("سلفون") || service.Contains("لمینیت") ||
            service.Contains("laminat", StringComparison.OrdinalIgnoreCase));

    private static void AddFinishing(string service, bool sheet,
        Action<string, string[]> add)
    {
        if (String.IsNullOrWhiteSpace(service)) return;
        if (IsLamination(service))
            add("WENCHUN | " + service, new[] { "WENCHUN" });
        else if (service.Contains("یووی") || service.Contains("UV", StringComparison.OrdinalIgnoreCase))
            add("UV | " + service, new[] { "TOPS-102", "HEIDELBERG" });
        else if (service.Contains("جعبه") && service.Contains("چسب"))
            add("FOLDER-GLUER | " + service, new[] { "FOLDER-GLUER" });
        else if (service.Contains("برش و بسته"))
            add("POLAR | " + service, new[] { "POLAR" });
        else if (service.Contains("قالب") || service.Contains("دیلن"))
        {
            if (sheet) add("SBL | " + service, new[] { "SBL" });
            else add("REVIEW | " + service, Array.Empty<string>());
        }
        else
            add("REVIEW | " + service, Array.Empty<string>());
    }

    private static string ReadString(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static bool ReadBool(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value)) return false;
        return value.ValueKind == JsonValueKind.True ||
            (value.ValueKind == JsonValueKind.String &&
             Boolean.TryParse(value.GetString(), out var enabled) && enabled);
    }
}
