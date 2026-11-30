using System.Globalization;
using ClosedXML.Excel;
using MobileBill.Application.Common;
using MobileBill.Application.Reports;
using MobileBill.Infrastructure.Persistence;

namespace MobileBill.Infrastructure.Reports;

public sealed class ClosedXmlBillingExcelReportService(MobileBillDbContext db, IClock clock, IVasReportService vasReports)
    : IBillingExcelReportService
{
    public const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string WorksheetName = "Monthly Bill Report";
    private const int HeaderRow = 5;
    private const int ColumnCount = 17;
    // 1-based positions of the columns written below; they follow BillingReportData.Headers.
    private const int NameColumn = 4, CallingNameColumn = 5, CategoryColumn = 6, DesignationColumn = 7, FactoryColumn = 8, DepartmentColumn = 9,
        PackageColumn = 10, CreditLimitColumn = 11, MonthlyRentalColumn = 12, ActualBillColumn = 13,
        VarianceColumn = 14, DeductionColumn = 15, ResponsibilityColumn = 16, RemarkColumn = 17;
    private const string MoneyFormat = "#,##0.00";
    // The summary amounts below the totals go in column D, beside their labels in columns A to C.
    private const int SummaryAmountColumn = NameColumn;
    private const double MaximumTextWidth = 50;
    // The summary line counting the numbers left out of the report because their actual bill is 0.00.
    public const string ZeroBillLabel = "Numbers with a zero bill (not listed)";

    public async Task<BillingExcelReportResult> ExportAsync(
        BillingExcelReportRequest request,
        CancellationToken cancellationToken)
    {
        var data = await BillingReportData.LoadAsync(db, request.BatchId, cancellationToken, request.FactoryCodes, request.CategoryCodes, request.SectionCodes);
        var vas = request.IncludeVas
            ? await vasReports.GetAsync(new VasReportRequest(request.BatchId, request.FactoryCodes, request.CategoryCodes, request.SectionCodes), cancellationToken)
            : null;
        var content = BuildWorkbook(data, vas);

        return new BillingExcelReportResult(
            data.BatchId,
            data.BillingYear,
            data.BillingMonth,
            data.FileName("xlsx"),
            ExcelContentType,
            content,
            data.BatchCalculatedGrandTotal,
            data.ExportedActualBillTotal,
            data.ExcludedActualBillTotal,
            data.Difference);
    }

    private byte[] BuildWorkbook(BillingReportData data, VasReportDto? vas)
    {
        var rows = data.Entries;
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(WorksheetName);
        sheet.ShowGridLines = false;
        sheet.Style.Font.FontName = "Arial";
        sheet.Style.Font.FontSize = 10;

        sheet.Range(1, 1, 1, ColumnCount).Merge();
        sheet.Cell(1, 1).Value = "Monthly Mobile Bill Report";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;
        sheet.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;

        sheet.Cell(2, 1).Value = "Billing Period";
        sheet.Cell(2, 2).Value = new DateTime(data.BillingYear, data.BillingMonth, 1)
            .ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        sheet.Cell(3, 1).Value = "Provider";
        sheet.Cell(3, 2).Value = data.ProviderName;
        sheet.Cell(3, 4).Value = "Corporate Code";
        sheet.Cell(3, 5).Value = data.CorporateCode;
        sheet.Cell(4, 1).Value = "Generated (UTC)";
        sheet.Cell(4, 2).Value = clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        sheet.Range(2, 1, 4, 1).Style.Font.Bold = true;
        sheet.Cell(3, 4).Style.Font.Bold = true;
        sheet.Cell(2, 4).Value = "Factory";
        sheet.Cell(2, 5).Value = data.FactoryLabel;
        sheet.Cell(2, 4).Style.Font.Bold = true;
        sheet.Cell(2, 7).Value = "Category";
        sheet.Cell(2, 8).Value = data.CategoryLabel;
        sheet.Cell(2, 7).Style.Font.Bold = true;
        sheet.Cell(3, 7).Value = "Section";
        sheet.Cell(3, 8).Value = data.SectionLabel;
        sheet.Cell(3, 7).Style.Font.Bold = true;
        sheet.Cell(4, 4).Value = BillingReportData.SystemGeneratedNotice;
        sheet.Cell(4, 4).Style.Font.Italic = true;

        for (var column = 1; column <= BillingReportData.Headers.Length; column++)
            sheet.Cell(HeaderRow, column).Value = BillingReportData.Headers[column - 1];

        var firstDataRow = HeaderRow + 1;
        for (var index = 0; index < rows.Count; index++)
        {
            var entry = rows[index];
            var targetRow = firstDataRow + index;
            sheet.Cell(targetRow, 1).Value = index + 1;
            sheet.Cell(targetRow, 2).Value = entry.MobileNumber;
            sheet.Cell(targetRow, ActualBillColumn).Value = entry.ActualBill;
            if (entry.Bill is not { } row) continue;
            sheet.Cell(targetRow, 3).Value = row.EmployeeEpf;
            sheet.Cell(targetRow, NameColumn).Value = row.DisplayName;
            sheet.Cell(targetRow, CallingNameColumn).Value = row.CallingName ?? string.Empty;
            sheet.Cell(targetRow, CategoryColumn).Value = row.Category ?? string.Empty;
            sheet.Cell(targetRow, DesignationColumn).Value = row.Designation ?? string.Empty;
            sheet.Cell(targetRow, FactoryColumn).Value = row.Factory ?? string.Empty;
            sheet.Cell(targetRow, DepartmentColumn).Value = row.Department ?? string.Empty;
            sheet.Cell(targetRow, PackageColumn).Value = row.PackageCode ?? string.Empty;
            sheet.Cell(targetRow, CreditLimitColumn).Value = row.CreditLimit;
            sheet.Cell(targetRow, MonthlyRentalColumn).Value = row.MonthlyRental;
            sheet.Cell(targetRow, VarianceColumn).Value = row.Variance;
            sheet.Cell(targetRow, DeductionColumn).Value = row.DisplayedDeduction;
            sheet.Cell(targetRow, ResponsibilityColumn).Value = row.ResponsibilityLabel;
            sheet.Cell(targetRow, RemarkColumn).Value = row.Remark ?? string.Empty;
        }

        var lastDataRow = HeaderRow + rows.Count;
        var table = sheet.Range(HeaderRow, 1, Math.Max(lastDataRow, firstDataRow), ColumnCount)
            .CreateTable("MonthlyBillReportTable");
        if (rows.Count == 0)
            table.DataRange?.Clear(XLClearOptions.Contents);
        table.Theme = XLTableTheme.None;
        table.ShowAutoFilter = true;

        var header = sheet.Range(HeaderRow, 1, HeaderRow, ColumnCount);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Font.Bold = true;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        header.Style.Alignment.WrapText = true;
        sheet.Row(HeaderRow).Height = 36;

        if (rows.Count > 0)
        {
            var body = sheet.Range(firstDataRow, 1, lastDataRow, ColumnCount);
            body.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            body.Style.Border.BottomBorder = XLBorderStyleValues.Hair;
            body.Style.Border.BottomBorderColor = XLColor.FromHtml("#D9E2F3");
            sheet.Range(firstDataRow, CreditLimitColumn, lastDataRow, DeductionColumn).Style.NumberFormat.Format = MoneyFormat;
            sheet.Range(firstDataRow, 2, lastDataRow, 3).Style.NumberFormat.Format = "@";
            // Anything still wider than its column after the widths are set wraps instead of running into the next column.
            sheet.Range(firstDataRow, NameColumn, lastDataRow, PackageColumn).Style.Alignment.WrapText = true;
        }

        var totalsRow = lastDataRow + 1;
        sheet.Cell(totalsRow, 1).Value = "Totals";
        sheet.Cell(totalsRow, CreditLimitColumn).Value = rows.Sum(item => item.Bill?.CreditLimit ?? 0m);
        sheet.Cell(totalsRow, MonthlyRentalColumn).Value = rows.Sum(item => item.Bill?.MonthlyRental ?? 0m);
        sheet.Cell(totalsRow, ActualBillColumn).Value = data.ExportedActualBillTotal;
        sheet.Cell(totalsRow, VarianceColumn).Value = rows.Sum(item => item.Bill?.Variance ?? 0m);
        sheet.Cell(totalsRow, DeductionColumn).Value = data.TotalDisplayedDeduction;
        sheet.Range(totalsRow, 1, totalsRow, ColumnCount).Style.Font.Bold = true;
        sheet.Range(totalsRow, 1, totalsRow, ColumnCount).Style.Border.TopBorder = XLBorderStyleValues.Double;
        sheet.Range(totalsRow, CreditLimitColumn, totalsRow, DeductionColumn).Style.NumberFormat.Format = MoneyFormat;

        if (data.ExcludedActualBillTotal > 0m)
        {
            WriteReconciliationRow(sheet, totalsRow + 2, "Provider / Batch Total", data.BatchCalculatedGrandTotal);
            WriteReconciliationRow(sheet, totalsRow + 3, "Less: Excluded Records", data.ExcludedActualBillTotal);
            WriteReconciliationRow(sheet, totalsRow + 4, "Report Actual Bill Total", data.ExportedActualBillTotal);
            sheet.Range(totalsRow + 2, 1, totalsRow + 4, 1).Style.Font.Bold = true;
        }

        // The Final Deduction column also lists what the company absorbs on By Company rows, so the
        // split between the two is spelled out below the totals.
        var splitRow = data.ExcludedActualBillTotal > 0m ? totalsRow + 6 : totalsRow + 2;
        WriteDeductionSplitRow(sheet, splitRow, "Deducted from Employees (By User)", data.DeductedFromEmployees);
        WriteDeductionSplitRow(sheet, splitRow + 1, "Borne by Company (By Company)", data.BorneByCompany);
        var lastSummaryRow = splitRow + 1;
        if (data.SimPoolCost > 0m)
        {
            lastSummaryRow++;
            WriteReconciliationRow(sheet, lastSummaryRow, "SIM Pool cost (numbers with no holder)", data.SimPoolCost);
        }
        if (data.ZeroBillCount > 0)
        {
            lastSummaryRow++;
            sheet.Cell(lastSummaryRow, 1).Value = ZeroBillLabel;
            var count = sheet.Cell(lastSummaryRow, SummaryAmountColumn);
            count.Value = data.ZeroBillCount;
            count.Style.NumberFormat.Format = "#,##0";
            count.Style.Font.Bold = true;
        }
        sheet.Range(splitRow, 1, lastSummaryRow, 1).Style.Font.Bold = true;

        sheet.Cell(lastSummaryRow + 2, 1).Value = BillingReportData.SystemGeneratedNotice;
        sheet.Cell(lastSummaryRow + 2, 1).Style.Font.Italic = true;

        sheet.SheetView.FreezeRows(HeaderRow);
        ApplyColumnWidths(sheet, firstDataRow, lastDataRow);
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.SetRowsToRepeatAtTop(HeaderRow, HeaderRow);
        sheet.PageSetup.Footer.Center.AddText(BillingReportData.SystemGeneratedNotice);

        if (vas is not null)
            VasReportService.AddVasSheet(workbook, vas, "VAS", clock.UtcNow, $"Factory: {data.FactoryLabel}; Category: {data.CategoryLabel}; Section: {data.SectionLabel}");

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteDeductionSplitRow(IXLWorksheet sheet, int row, string label, decimal amount) => WriteSummaryRow(sheet, row, label, amount);

    private static void WriteReconciliationRow(IXLWorksheet sheet, int row, string label, decimal amount) => WriteSummaryRow(sheet, row, label, amount);

    // Summary lines below the totals: the label fills the first columns and its amount sits right next to it.
    private static void WriteSummaryRow(IXLWorksheet sheet, int row, string label, decimal amount)
    {
        sheet.Cell(row, 1).Value = label;
        var value = sheet.Cell(row, SummaryAmountColumn);
        value.Value = amount;
        value.Style.NumberFormat.Format = MoneyFormat;
        value.Style.Font.Bold = true;
    }

    private static void ApplyColumnWidths(IXLWorksheet sheet, int firstDataRow, int lastDataRow)
    {
        var widths = new[] { 9d, 16d, 14d, 30d, 18d, 22d, 28d, 22d, 20d, 16d, 17d, 15d, 15d, 15d, 15d, 22d, 28d };
        for (var column = 1; column <= widths.Length; column++)
        {
            var width = widths[column - 1];
            // Text columns grow to their longest entry so names such as a long factory or department are not cut off by the next column.
            if (column is >= NameColumn and <= PackageColumn && lastDataRow >= firstDataRow)
            {
                var longest = Enumerable.Range(firstDataRow, lastDataRow - firstDataRow + 1).Max(row => sheet.Cell(row, column).GetString().Length);
                width = Math.Min(MaximumTextWidth, Math.Max(width, longest * 1.15 + 2));
            }
            sheet.Column(column).Width = width;
        }
    }
}
