using System.Globalization;
using HamiChap_MES_ERP.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;

namespace HamiChap_MES_ERP.Components.Pages.Inventory.Stock;

public partial class Index
{
    [Inject] private IJSRuntime Js { get; set; } = default!;
    [Inject] private ILogger<Index> Logger { get; set; } = default!;

    private bool showExcelImport;
    private bool workbookBusy;
    private string? workbookError;
    private int workbookInputVersion;
    private CountReview? countReview;
    private int reviewPage = 1;

    private sealed record CountComparison(StockWorkbook.CountRow Count, string ItemLabel, string OwnerLabel, decimal? Current)
    {
        public decimal? Difference => Count.OnHand - Current;
    }

    private sealed record CountReview(string Area, string FileName, IReadOnlyList<CountComparison> Rows)
    {
        public int Changed { get; } = Rows.Count(row => row.Difference is decimal difference && difference != 0);
        public int Unmatched { get; } = Rows.Count(row => row.Current is null);
    }

    private string WorkbookText(string english, string persian) => LocalizationService.IsPersian ? persian : english;

    private static string FormatCount(decimal quantity, bool signed = false) =>
        (signed && quantity > 0 ? "+" : "") + quantity.ToString("G29", CultureInfo.CurrentCulture);

    private void ToggleExcelImport()
    {
        showExcelImport = !showExcelImport;
        workbookError = null;
    }

    private async Task ExportExcel()
    {
        if (!canViewStock || workbookBusy) return;
        workbookBusy = true;
        workbookError = null;
        var area = stockArea;
        var owner = ownerFilter;
        var search = searchText;
        try
        {
            await using var db = await DbFactory.CreateDbContextAsync();
            var stock = await OrderSummaries(Summarize(PositiveBalances(db, area), owner, search))
                .Take(StockWorkbook.MaxRows + 1)
                .ToListAsync();
            if (stock.Count > StockWorkbook.MaxRows)
            {
                workbookError = WorkbookText($"Filter the stock to {StockWorkbook.MaxRows:N0} rows or fewer before exporting.",
                    $"پیش از خروجی گرفتن، موجودی را به {StockWorkbook.MaxRows:N0} ردیف یا کمتر محدود کنید.");
                return;
            }

            var rows = stock.Select(row => new StockWorkbook.ExportRow(row.ItemCode, row.ItemName, row.CustomerCode,
                row.CustomerName ?? LocalizationService["CompanyInventory"], row.OnHandQuantity,
                row.ReservedQuantity, row.AvailableQuantity));
            using var stream = StockWorkbook.Write(area, LocalizationService.IsPersian, rows);
            using var streamReference = new DotNetStreamReference(stream, leaveOpen: true);
            await using var module = await Js.InvokeAsync<IJSObjectReference>("import", "./js/downloadFile.js");
            var fileName = $"stock-{area}-{DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
            await module.InvokeVoidAsync("downloadFile", fileName, StockWorkbook.ContentType, streamReference);
        }
        catch (JSDisconnectedException)
        {
            // The page was closed before the download completed.
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Could not export stock as an Excel workbook");
            workbookError = WorkbookText("The stock workbook could not be exported.", "خروجی اکسل موجودی آماده نشد.");
        }
        finally
        {
            workbookBusy = false;
        }
    }

    private async Task ImportExcel(InputFileChangeEventArgs args)
    {
        if (!canViewStock || workbookBusy) return;
        workbookBusy = true;
        workbookError = null;
        countReview = null;
        var area = stockArea;
        try
        {
            if (args.FileCount != 1 ||
                !Path.GetExtension(args.File.Name).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ||
                args.File.Size > StockWorkbook.MaxUploadBytes)
            {
                workbookError = WorkbookText("Choose an .xlsx file up to 8 MB.", "یک فایل ‎.xlsx تا حجم ۸ مگابایت انتخاب کنید.");
                return;
            }

            var file = args.File;
            using var stream = new MemoryStream();
            await using (var upload = file.OpenReadStream(StockWorkbook.MaxUploadBytes))
                await upload.CopyToAsync(stream);
            stream.Position = 0;

            StockWorkbook.ImportedCounts imported;
            try
            {
                imported = StockWorkbook.Read(stream, area, LocalizationService.IsPersian);
            }
            catch (StockWorkbook.InvalidWorkbook exception)
            {
                workbookError = exception.Message;
                return;
            }
            catch (Exception exception)
            {
                Logger.LogDebug("Could not read a stock workbook ({ExceptionType})", exception.GetType().Name);
                workbookError = WorkbookText("This file could not be read as an Excel workbook.", "این فایل به‌عنوان فایل اکسل قابل خواندن نیست.");
                return;
            }

            countReview = await CompareCounts(imported, file.Name);
            reviewPage = 1;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Could not review imported stock counts");
            workbookError = WorkbookText("The stock counts could not be reviewed. Try uploading the workbook again.",
                "بررسی مقادیر موجودی انجام نشد. فایل اکسل را دوباره بارگذاری کنید.");
        }
        finally
        {
            workbookInputVersion++;
            workbookBusy = false;
        }
    }

    private async Task<CountReview> CompareCounts(StockWorkbook.ImportedCounts imported, string fileName)
    {
        var itemCodes = imported.Rows.Select(row => row.ItemCode.ToUpperInvariant()).Distinct().ToArray();
        var customerCodes = imported.Rows.Where(row => row.CustomerCode.Length > 0)
            .Select(row => row.CustomerCode.ToUpperInvariant()).Distinct().ToArray();

        await using var db = await DbFactory.CreateDbContextAsync();
        var items = await db.Items.AsNoTracking().Where(item => itemCodes.Contains(item.Code.ToUpper()))
            .Select(item => new { item.Id, item.Code, item.Name }).ToListAsync();
        var customers = await db.Customers.AsNoTracking().Where(customer => customerCodes.Contains(customer.Code.ToUpper()))
            .Select(customer => new { customer.Id, customer.Code, customer.Name }).ToListAsync();
        // A case-sensitive database can contain codes that differ only in case. An ambiguous code
        // must never resolve to an arbitrary item or customer.
        var itemsByCode = items.GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var customersByCode = customers.GroupBy(customer => customer.Code, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var itemIds = itemsByCode.Values.Select(item => item.Id).ToArray();
        var customerIds = customersByCode.Values.Select(customer => (int?)customer.Id).ToArray();
        var compareCompanyStock = imported.Rows.Any(row => row.CustomerCode.Length == 0);
        var current = await PositiveBalances(db, imported.Area)
            .Where(balance => itemIds.Contains(balance.ItemId) &&
                (compareCompanyStock && balance.CustomerId == null || customerIds.Contains(balance.CustomerId)))
            .GroupBy(balance => new { balance.ItemId, balance.CustomerId })
            .Select(group => new { group.Key.ItemId, group.Key.CustomerId, OnHand = group.Sum(balance => balance.OnHandQuantity) })
            .ToDictionaryAsync(row => (row.ItemId, row.CustomerId), row => row.OnHand);

        var companyInventory = LocalizationService["CompanyInventory"];
        var comparisons = new List<CountComparison>(imported.Rows.Count);
        foreach (var row in imported.Rows)
        {
            var item = itemsByCode.GetValueOrDefault(row.ItemCode);
            var customer = customersByCode.GetValueOrDefault(row.CustomerCode);
            var companyOwned = row.CustomerCode.Length == 0;
            decimal? onHand = item is not null && (companyOwned || customer is not null)
                ? current.GetValueOrDefault((item.Id, customer?.Id))
                : null;
            var itemLabel = item is null ? row.ItemCode : $"{item.Code} · {item.Name}";
            var ownerLabel = companyOwned ? companyInventory : customer is null ? row.CustomerCode : $"{customer.Code} · {customer.Name}";
            comparisons.Add(new CountComparison(row, itemLabel, ownerLabel, onHand));
        }

        return new CountReview(imported.Area, fileName, comparisons);
    }
}
