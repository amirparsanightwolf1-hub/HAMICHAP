namespace HamiChap_MES_ERP.Models.Sales;

public sealed class SheetJobSpecification : IPrintMaterial
{
    public string JobTitle { get; set; } = "";

    public bool HasInspector { get; set; }
    public bool HasSample { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DesignRequired { get; set; }

    // Reusable finished product in the inventory item master.
    public int? FinishedProductItemId { get; set; }
    // Relative URL of the artwork uploaded specifically for this job.
    public string ArtworkRelativePath { get; set; } = "";
    public string ArtworkOriginalFileName { get; set; } = "";
    // Multiple artwork files; singular properties above remain for backwards compatibility.
    public List<JobArtworkFile> ArtworkFiles { get; set; } = new();
    public string Referrer { get; set; } = "";
    public string RequiredItems { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MaterialFamily { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? MaterialThicknessMicron { get; set; }
    public string PaperType { get; set; } = "";
    public string Zinc { get; set; } = "";
    // Null follows the selected process and spot colors; a number is a manual override.
    public int? PrintingPlateCountOverride { get; set; }
    public string Die { get; set; } = "";
    public string Cliche { get; set; } = "";
    public string ProductionLocation { get; set; } = "";
    public string PaymentMethod { get; set; } = "";
    public List<RollPantoneColor>? FrontPantoneSwatches { get; set; }
    public List<RollPantoneColor>? BackPantoneSwatches { get; set; }
    public string? FrontPantoneColors { get; set; }
    public string? BackPantoneColors { get; set; }

    // Retain existing free-form instructions without adding plates for unstructured text.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MixedFrontColors { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MixedBackColors { get; set; }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(FrontPantoneSwatches), nameof(BackPantoneSwatches))]
    public void LoadSpotColors()
    {
        FrontPantoneSwatches ??= RollPantoneColor.FromLegacyReferences(FrontPantoneColors ?? "");
        BackPantoneSwatches ??= RollPantoneColor.FromLegacyReferences(BackPantoneColors ?? "");
    }

    public string PrintingNotes { get; set; } = "";
    public string OrderNumber { get; set; } = "";

    public int? PrintRunSheets { get; set; }

    // Dimensions before cutting.
    public decimal? BeforeCutLengthCm { get; set; }
    public decimal? BeforeCutWidthCm { get; set; }

    // Older specifications derive this choice from their saved cut details.
    public bool? SheetsAreCut { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PaperCutStage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? PaperPrintMinutes { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool RequiresSheetCut => SheetsAreCut ?? (CutLengthCm.HasValue || CutWidthCm.HasValue || SheetCount.HasValue);

    // Finished dimensions after cutting (existing fields retained for compatibility).
    public decimal? CutLengthCm { get; set; }
    public decimal? CutWidthCm { get; set; }
    public string SheetOrientation { get; set; } = "";
    public int? Grammage { get; set; }
    public int? SheetCount { get; set; }

    // Services, finishings, and print-color choices; pricing workflow remains shared.
    public List<string> SelectedServices { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? DieMoldCount { get; set; }
    public Dictionary<string, string> ToolingProviders { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> FinishingDetails { get; set; } = new();
    public const string PackagingService = "برش و بسته‌بندی";

    // Keep instructions in the same service record that production reads.
    [System.Text.Json.Serialization.JsonIgnore]
    public string PackagingInstructions
    {
        get => FinishingDetails.GetValueOrDefault(PackagingService)?.GetValueOrDefault(nameof(PackagingInstructions)) ?? "";
        set
        {
            if (!SelectedServices.Contains(PackagingService)) return;
            if (!FinishingDetails.TryGetValue(PackagingService, out var details))
                FinishingDetails[PackagingService] = details = new();
            if (string.IsNullOrWhiteSpace(value)) details.Remove(nameof(PackagingInstructions));
            else details[nameof(PackagingInstructions)] = value.Trim();
            if (details.Count == 0) FinishingDetails.Remove(PackagingService);
        }
    }

    public JobMaterialPlan MaterialPlan { get; set; } = new();
}
