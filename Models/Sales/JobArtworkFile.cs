namespace HamiChap_MES_ERP.Models.Sales;

/// <summary>One artwork file attached to a sales job.</summary>
public sealed class JobArtworkFile
{
    public const string CorelDrawExtension = ".cdr";

    public string RelativePath { get; set; } = "";
    public string OriginalFileName { get; set; } = "";

    public static bool IsCorelDraw(string path) =>
        path.EndsWith(CorelDrawExtension, StringComparison.OrdinalIgnoreCase);
}
