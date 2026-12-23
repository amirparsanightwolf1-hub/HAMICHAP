using System.Text.Json.Serialization;

namespace HamiChap_MES_ERP.Models.Sales;

public sealed class SheetJobSpecification
{
    public string JobTitle { get; set; } = "";

    public bool HasInspector { get; set; }
    public bool HasSample { get; set; }

    // Reusable finished product in the inventory item master.
    public int? FinishedProductItemId { get; set; }
    // Relative URL of the artwork uploaded specifically for this job.
    public string ArtworkRelativePath { get; set; } = "";
    public string ArtworkOriginalFileName { get; set; } = "";
    // Multiple artwork files; singular properties above remain for backwards compatibility.
    public List<JobArtworkFile> ArtworkFiles { get; set; } = new();
    public string Referrer { get; set; } = "";
    public string RequiredItems { get; set; } = "";
    public string PaperType { get; set; } = "";
    public string Zinc { get; set; } = "";
    // Null follows the selected process and spot colors; a number is a manual override.
    public int? PrintingPlateCountOverride { get; set; }
    public string Die { get; set; } = "";
    public string Cliche { get; set; } = "";
    public string ProductionLocation { get; set; } = "";
    public string PaymentMethod { get; set; } = "";
    public string PrintingNotes { get; set; } = "";
    public string OrderNumber { get; set; } = "";

    public int? PrintRunSheets { get; set; }

    // Keep the existing JSON keys for material planning and historical jobs.
    public decimal? BeforeCutLengthCm { get; set; }
    public decimal? BeforeCutWidthCm { get; set; }
    public bool? SheetsAreCut { get; set; }
    public decimal? CutLengthCm { get; set; }
    public decimal? CutWidthCm { get; set; }
    public string SheetOrientation { get; set; } = "";
    public int? Grammage { get; set; }
    public int? SheetCount { get; set; }

    // Prefer a complete finished size on older jobs. Never mix two different sizes.
    private bool UseFinishedSize => SheetsAreCut != false &&
        ((CutLengthCm is > 0 && CutWidthCm is > 0) ||
         (BeforeCutLengthCm is null && BeforeCutWidthCm is null));

    [JsonIgnore]
    public decimal? LengthCm
    {
        get => UseFinishedSize ? CutLengthCm : BeforeCutLengthCm;
        set => SetDimensions(value, WidthCm);
    }

    [JsonIgnore]
    public decimal? WidthCm
    {
        get => UseFinishedSize ? CutWidthCm : BeforeCutWidthCm;
        set => SetDimensions(LengthCm, value);
    }

    private void SetDimensions(decimal? length, decimal? width)
    {
        BeforeCutLengthCm = length;
        BeforeCutWidthCm = width;
        CutLengthCm = CutWidthCm = null;
    }

    // Preserve the quantity used for existing order lines until the user edits it.
    [JsonIgnore]
    public int? CirculationCount
    {
        get => SheetsAreCut != false && SheetCount is > 0 ? SheetCount : PrintRunSheets;
        set
        {
            PrintRunSheets = value;
            SheetCount = null;
        }
    }

    // Services, finishings, and print-color choices; pricing workflow remains shared.
    public List<string> SelectedServices { get; set; } = new();
    public Dictionary<string, string> ToolingProviders { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> FinishingDetails { get; set; } = new();
    public JobMaterialPlan MaterialPlan { get; set; } = new();
}
