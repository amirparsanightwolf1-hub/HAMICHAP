using System.Globalization;
using System.IO.Compression;
using ClosedXML.Excel;

namespace HamiChap_MES_ERP.Services;

internal static class StockWorkbook
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const int MaxUploadBytes = 8 * 1024 * 1024;
    public const int MaxRows = 10_000;
    public static IReadOnlyList<string> Areas { get; } = ["storage", "materials", "finished", "production"];

    private static readonly (string English, string Persian)[] Headers =
    [
        ("Item code", "کد کالا"),
        ("Item", "کالا"),
        ("Customer code", "کد مشتری"),
        ("Owner", "مالک"),
        ("On hand", "موجودی فیزیکی"),
        ("Reserved", "رزرو شده"),
        ("Usable available", "موجودی قابل استفاده")
    ];

    public static string AreaName(string area, bool persian) => area switch
    {
        "materials" => persian ? "مواد اولیه و ملزومات" : "Materials & supplies",
        "finished" => persian ? "محصول نهایی" : "Finished goods",
        "production" => persian ? "موجودی سالن تولید" : "Production floor",
        _ => persian ? "موجودی انبار" : "Stored stock"
    };

    public sealed record ExportRow(string ItemCode, string ItemName, string? CustomerCode, string Owner,
        decimal OnHand, decimal Reserved, decimal Available);

    public sealed record CountRow(int Number, string ItemCode, string CustomerCode, decimal OnHand);

    public sealed record ImportedCounts(string Area, IReadOnlyList<CountRow> Rows);

    public sealed class InvalidWorkbook(string message) : Exception(message);

    public static MemoryStream Write(string area, bool persian, IEnumerable<ExportRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(AreaName(area, persian));
        sheet.RightToLeft = persian;
        double[] widths = [20, 36, 20, 30, 19, 19, 23];
        for (var i = 0; i < Headers.Length; i++)
        {
            sheet.Cell(1, i + 1).Value = persian ? Headers[i].Persian : Headers[i].English;
            sheet.Column(i + 1).Width = widths[i];
        }

        var header = sheet.Range(1, 1, 1, Headers.Length);
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#234563");
        sheet.SheetView.FreezeRows(1);

        var rowNumber = 2;
        foreach (var row in rows)
        {
            sheet.Cell(rowNumber, 1).Value = row.ItemCode;
            sheet.Cell(rowNumber, 2).Value = row.ItemName;
            sheet.Cell(rowNumber, 3).Value = row.CustomerCode ?? "";
            sheet.Cell(rowNumber, 4).Value = row.Owner;
            WriteQuantity(sheet.Cell(rowNumber, 5), row.OnHand);
            WriteQuantity(sheet.Cell(rowNumber, 6), row.Reserved);
            WriteQuantity(sheet.Cell(rowNumber, 7), row.Available);
            rowNumber++;
        }

        sheet.Range(1, 1, rowNumber - 1, Headers.Length).SetAutoFilter();
        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    public static ImportedCounts Read(Stream stream, string selectedArea, bool persian)
    {
        string Message(string english, string farsi) => persian ? farsi : english;

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (archive.Entries.Count > 1_000 || archive.Entries.Sum(entry => entry.Length) > 48 * 1024 * 1024)
                throw new InvalidWorkbook(Message("This workbook is too large.", "حجم این فایل اکسل بیش از حد مجاز است."));
        }

        stream.Position = 0;
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet(1);
        var area = Areas.FirstOrDefault(area => sheet.Name.Equals(AreaName(area, false), StringComparison.OrdinalIgnoreCase)
            || sheet.Name == AreaName(area, true)) ?? selectedArea;

        int FindColumn(int headerIndex)
        {
            var header = Headers[headerIndex];
            var matches = sheet.Row(1).CellsUsed()
                .Where(cell => !cell.HasFormula && cell.DataType == XLDataType.Text)
                .Where(cell => cell.GetString().Trim().Equals(header.English, StringComparison.OrdinalIgnoreCase)
                    || cell.GetString().Trim() == header.Persian)
                .Take(2).ToArray();
            if (matches.Length != 1)
                throw new InvalidWorkbook(Message($"The first row must contain one “{header.English}” column.",
                    $"سطر اول باید دقیقاً یک ستون «{header.Persian}» داشته باشد."));

            return matches[0].Address.ColumnNumber;
        }

        var itemColumn = FindColumn(0);
        var customerColumn = FindColumn(2);
        var countColumn = FindColumn(4);
        var counts = new List<CountRow>();
        var keys = new HashSet<(string Item, string Customer)>();
        foreach (var row in sheet.RowsUsed(XLCellsUsedOptions.Contents))
        {
            var number = row.RowNumber();
            if (number == 1)
                continue;

            if (number > MaxRows + 1)
                throw new InvalidWorkbook(Message($"The workbook can contain up to {MaxRows:N0} stock rows.",
                    $"حداکثر تعداد ردیف‌های موجودی {MaxRows:N0} است."));

            var itemCell = row.Cell(itemColumn);
            var customerCell = row.Cell(customerColumn);
            var countCell = row.Cell(countColumn);
            if (itemCell.IsEmpty() && customerCell.IsEmpty() && countCell.IsEmpty())
                continue;

            if (itemCell.HasFormula || customerCell.HasFormula || countCell.HasFormula)
                throw new InvalidWorkbook(Message($"Row {number} must use values for the codes and count.",
                    $"در ردیف {number} برای کدها و موجودی از مقدار ثابت استفاده کنید."));

            var item = itemCell.GetString().Trim();
            var customer = customerCell.GetString().Trim();
            if (item.Length == 0 || !TryReadQuantity(countCell, out var quantity) || quantity < 0)
                throw new InvalidWorkbook(Message($"Row {number} needs an item code and a nonnegative on-hand quantity.",
                    $"ردیف {number} باید کد کالا و مقدار موجودی فیزیکی غیرمنفی داشته باشد."));

            if (!keys.Add((item.ToUpperInvariant(), customer.ToUpperInvariant())))
                throw new InvalidWorkbook(Message($"Row {number} repeats an item and customer combination.",
                    $"ترکیب کالا و مشتری در ردیف {number} تکراری است."));

            counts.Add(new CountRow(number, item, customer, quantity));
        }

        if (counts.Count == 0)
            throw new InvalidWorkbook(Message("The workbook has no stock counts to review.",
                "فایل اکسل هیچ مقدار موجودی برای بررسی ندارد."));

        return new ImportedCounts(area, counts);
    }

    private static void WriteQuantity(IXLCell cell, decimal value)
    {
        // Excel stores 15 significant digits. Keep unusually large exact quantities as text.
        var rounded = decimal.Parse(value.ToString("G15", CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture);
        cell.Value = value == rounded ? (XLCellValue)value : value.ToString(CultureInfo.InvariantCulture);
        cell.Style.NumberFormat.Format = "0.###";
    }

    private static bool TryReadQuantity(IXLCell cell, out decimal quantity)
    {
        if (cell.DataType == XLDataType.Number)
            return cell.TryGetValue(out quantity);
        if (cell.DataType == XLDataType.Text)
        {
            const NumberStyles style = NumberStyles.Float;
            var text = string.Concat(cell.GetString().Select(character => character switch
            {
                >= '۰' and <= '۹' => (char)('0' + character - '۰'),
                >= '٠' and <= '٩' => (char)('0' + character - '٠'),
                '٫' => '.',
                _ => character
            }));
            return decimal.TryParse(text, style, CultureInfo.InvariantCulture, out quantity)
                || decimal.TryParse(text, style, CultureInfo.CurrentCulture, out quantity);
        }

        quantity = 0;
        return false;
    }
}
