using System.Net;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MobileBill.Application.Common;
using MobileBill.Domain.Entities;
using MobileBill.Domain.Enums;
using MobileBill.Infrastructure.Persistence;

namespace MobileBill.IntegrationTests.Reports;

public sealed class BillingExcelReportApiTests
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private static readonly DateTimeOffset GeneratedAt = new(2026, 9, 8, 5, 30, 0, TimeSpan.Zero);
    private static readonly string[] ExpectedHeaders =
    [
        "Serial", "Mobile Phone", "EPF", "Name With Initials", "Calling Name", "Category", "Designation", "Factory", "Department",
        "Package", "Monthly Credit Limit", "Monthly Rental", "Actual Bill", "Variance", "Deduction",
        "Deduction Responsibility", "Remark"
    ];

    [Theory]
    [InlineData(BillBatchStatus.Draft)]
    [InlineData(BillBatchStatus.Uploaded)]
    [InlineData(BillBatchStatus.Parsed)]
    [InlineData(BillBatchStatus.Validated)]
    [InlineData(BillBatchStatus.ITReview)]
    [InlineData(BillBatchStatus.HRApproval)]
    [InlineData(BillBatchStatus.FinanceApproval)]
    public async Task Non_completed_batch_cannot_be_exported(BillBatchStatus status)
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(status, [ValidRow()], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData(BillBatchStatus.Completed)]
    [InlineData(BillBatchStatus.Locked)]
    public async Task Completed_and_locked_batches_can_be_exported(BillBatchStatus status)
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(status, [ValidRow(actualBill: 0m, finalDeduction: 0m)], 0m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Export_uses_stored_values_and_reconciles_excluded_rows()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499198", Responsibility.ByUser, 120.25m, 100m, 20m, -999.99m, 0m, "Approved waiver"),
            ValidRow("761499199", Responsibility.ByCompany, 80m, 40m, 10m, 77.77m, 0m, "Company charge"),
            ValidRow("768791861", null, 5m, status: MonthlyBillStatus.Excluded, assessed: false)
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 205.25m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExcelContentType, response.Content.Headers.ContentType?.MediaType);
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        Assert.Equal("Mobile_Bill_Report_2026_08.xlsx", fileName);

        await using var content = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var sheet = workbook.Worksheet("Monthly Bill Report");
        Assert.Equal("Monthly Mobile Bill Report", sheet.Cell("A1").GetString());
        Assert.Equal("August 2026", sheet.Cell("B2").GetString());
        Assert.Contains("Dialog Telecom", sheet.Cell("B3").GetString());
        Assert.Equal("2026-09-08 05:30", sheet.Cell("B4").GetString());
        Assert.Equal(ExpectedHeaders, sheet.Range("A5:Q5").Cells().Select(cell => cell.GetString()));
        Assert.True(sheet.Cell("R5").IsEmpty());

        var table = sheet.Table("MonthlyBillReportTable");
        Assert.Equal(2, table.DataRange!.RowCount());
        Assert.True(table.ShowAutoFilter);
        Assert.Equal("761499198", table.DataRange.Cell(1, 2).GetString());
        // No initials on the employee record: the full name on the bill is shown, followed by the calling name.
        Assert.Equal(("Employee One", "Sam"), (table.DataRange.Cell(1, 4).GetString(), table.DataRange.Cell(1, 5).GetString()));
        Assert.Equal(120.25m, table.DataRange.Cell(1, 13).GetValue<decimal>());
        Assert.Equal(-999.99m, table.DataRange.Cell(1, 14).GetValue<decimal>());
        Assert.Equal(0m, table.DataRange.Cell(1, 15).GetValue<decimal>());
        Assert.Equal("By User", table.DataRange.Cell(1, 16).GetString());
        Assert.Equal("By Company", table.DataRange.Cell(2, 16).GetString());
        // By Company rows list the excess the company absorbs (999.88 is the seeded CalculatedExcess).
        Assert.Equal(999.88m, table.DataRange.Cell(2, 15).GetValue<decimal>());
        Assert.DoesNotContain(table.DataRange.Rows(), row => row.Cell(2).GetString() == "768791861");

        var totalsRow = table.RangeAddress.LastAddress.RowNumber + 1;
        Assert.Equal("Totals", sheet.Cell(totalsRow, 1).GetString());
        Assert.Equal(200.25m, sheet.Cell(totalsRow, 13).GetValue<decimal>());
        Assert.Equal("Provider / Batch Total", sheet.Cell(totalsRow + 2, 1).GetString());
        Assert.Equal(205.25m, sheet.Cell(totalsRow + 2, 4).GetValue<decimal>());
        Assert.Equal("Less: Excluded Records", sheet.Cell(totalsRow + 3, 1).GetString());
        Assert.Equal(5m, sheet.Cell(totalsRow + 3, 4).GetValue<decimal>());
        Assert.Equal("Report Actual Bill Total", sheet.Cell(totalsRow + 4, 1).GetString());
        Assert.Equal(200.25m, sheet.Cell(totalsRow + 4, 4).GetValue<decimal>());
        Assert.Equal("#,##0.00", sheet.Cell(totalsRow, 13).Style.NumberFormat.Format);
        Assert.Equal(999.88m, sheet.Cell(totalsRow, 15).GetValue<decimal>());
        Assert.Equal("Deducted from Employees (By User)", sheet.Cell(totalsRow + 6, 1).GetString());
        Assert.Equal(0m, sheet.Cell(totalsRow + 6, 4).GetValue<decimal>());
        Assert.Equal("Borne by Company (By Company)", sheet.Cell(totalsRow + 7, 1).GetString());
        Assert.Equal(999.88m, sheet.Cell(totalsRow + 7, 4).GetValue<decimal>());
    }

    [Fact]
    public async Task Unassessed_included_row_blocks_export()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow(assessed: false)], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Monthly bill for mobile 761499100 has not been assessed. Assign its responsibility on the Monthly Bill Review screen", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Several_unassessed_rows_are_all_named_in_one_message()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow("761499101", assessed: false), ValidRow("761499102", assessed: false), ValidRow("761499103")], 300m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("2 monthly bills have not been assessed: 761499101, 761499102. Filter the Monthly Bill Review screen by Unassessed", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Assessed_row_with_null_responsibility_blocks_export()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow(responsibility: null)], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Missing_required_transaction_snapshot_blocks_export()
    {
        using var fixture = new ReportApiFixture();
        var row = ValidRow() with { EmployeeName = " " };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [row], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Unresolved_exception_lines_are_exported_with_employee_columns_blank()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow(actualBill: 100m)], 130m, [("742253933", 30m)]);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var content = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var sheet = workbook.Worksheet("Monthly Bill Report");
        var table = sheet.Table("MonthlyBillReportTable");
        Assert.Equal(2, table.DataRange!.RowCount());
        var exceptionRow = Assert.Single(table.DataRange.Rows(), row => row.Cell(2).GetString() == "742253933");
        Assert.Equal(30m, exceptionRow.Cell(13).GetValue<decimal>());
        foreach (var column in new[] { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14, 15, 16, 17 })
            Assert.True(exceptionRow.Cell(column).IsEmpty(), $"Column {column} should be blank for an exception line.");
        var totalsRow = table.RangeAddress.LastAddress.RowNumber + 1;
        Assert.Equal(130m, sheet.Cell(totalsRow, 13).GetValue<decimal>());
    }

    [Theory]
    [InlineData(BillBatchStatus.Draft)]
    [InlineData(BillBatchStatus.Validated)]
    [InlineData(BillBatchStatus.FinanceApproval)]
    public async Task Non_completed_batch_cannot_be_exported_as_pdf(BillBatchStatus status)
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(status, [ValidRow()], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Pdf_export_has_the_same_data_as_the_excel_report_and_the_system_generated_notice()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499198", Responsibility.ByUser, 120.25m, 100m, 20m, -999.99m, 0m, "Approved waiver"),
            ValidRow("761499199", Responsibility.ByCompany, 80m, 40m, 10m, 77.77m, 0m, "Company charge"),
            ValidRow("768791861", null, 5m, status: MonthlyBillStatus.Excluded, assessed: false)
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 235.25m, [("742253933", 30m)]);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        Assert.Equal("Mobile_Bill_Report_2026_08.pdf", fileName);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(bytes);
        var text = string.Join(" ", pdf.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        Assert.Contains("Monthly Mobile Bill Report", text);
        Assert.Contains("August 2026", text);
        Assert.Contains("2026-09-08 05:30", text);
        Assert.Contains("761499198", text);
        Assert.Contains("761499199", text);
        Assert.Contains("742253933", text);          // exception line, employee columns blank
        Assert.DoesNotContain("768791861", text);    // excluded rows stay out of the report
        Assert.Contains("120.25", text);
        Assert.Contains("999.88", text);             // By Company row shows the excess the company absorbs
        Assert.Contains("By Company", text);
        Assert.Contains("Borne by Company (By Company)", text);
        Assert.Contains("Less: Excluded Records", text);
        Assert.Contains("This is a system generated report. No signature required.", text);
        // The signature fields close the report, after the last row and the summary.
        var lastPage = string.Join(" ", pdf.GetPage(pdf.NumberOfPages).GetWords().Select(word => word.Text));
        Assert.Contains("IT Engineer Head of IT Group HR Manager CFO", lastPage);
        Assert.True(text.LastIndexOf("Borne by Company", StringComparison.Ordinal) < text.LastIndexOf("Group HR Manager", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Excel_text_columns_widen_to_fit_long_factory_and_department_names()
    {
        using var fixture = new ReportApiFixture();
        const string factory = "GUSTON LANKA (PVT) LTD (GLL)", department = "INFORMATION TECHNOLOGY (IT)";
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow(actualBill: 100m) with { Factory = factory, Department = department }], 100m);

        await using var content = await (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel")).Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var sheet = workbook.Worksheet("Monthly Bill Report");

        Assert.Equal(factory, sheet.Cell(6, 8).GetString());
        Assert.True(sheet.Column(8).Width >= factory.Length + 2);
        Assert.True(sheet.Column(9).Width >= department.Length + 2);
        Assert.True(sheet.Cell(6, 8).Style.Alignment.WrapText);
    }

    [Fact]
    public async Task Excel_report_also_shows_the_system_generated_notice()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow(actualBill: 100m)], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        await using var content = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var sheet = workbook.Worksheet("Monthly Bill Report");
        Assert.Equal("This is a system generated report. No signature required.", sheet.Cell("D4").GetString());
        var lastUsedRow = sheet.LastRowUsed()!.RowNumber();
        Assert.Equal("This is a system generated report. No signature required.", sheet.Cell(lastUsedRow, 1).GetString());
    }

    [Fact]
    public async Task Factory_report_contains_only_that_factorys_bills_in_excel_and_pdf()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499198", actualBill: 100m),
            ValidRow("761499199", actualBill: 80m) with { Factory = "Factory B" },
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 210m, [("742253933", 30m)]);

        var excel = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel?factoryCode=FB");

        Assert.Equal(HttpStatusCode.OK, excel.StatusCode);
        Assert.Equal("Mobile_Bill_Report_2026_08_FB.xlsx", excel.Content.Headers.ContentDisposition?.FileNameStar ?? excel.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        await using (var content = await excel.Content.ReadAsStreamAsync())
        {
            using var workbook = new XLWorkbook(content);
            var sheet = workbook.Worksheet("Monthly Bill Report");
            Assert.Equal("Factory B (FB)", sheet.Cell("E2").GetString());
            var table = sheet.Table("MonthlyBillReportTable");
            var only = Assert.Single(table.DataRange!.Rows());
            Assert.Equal("761499199", only.Cell(2).GetString());
            Assert.Equal(80m, sheet.Cell(table.RangeAddress.LastAddress.RowNumber + 1, 13).GetValue<decimal>());
        }

        var pdf = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf?factoryCode=FB");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        using var document = UglyToad.PdfPig.PdfDocument.Open(await pdf.Content.ReadAsByteArrayAsync());
        var text = string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        Assert.Contains("761499199", text);
        Assert.DoesNotContain("761499198", text);
        Assert.DoesNotContain("742253933", text);    // exception lines belong to no factory
        Assert.Contains("(FB)", text);
    }

    [Fact]
    public async Task Full_report_says_all_factories_and_unknown_factory_is_not_found()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow(actualBill: 100m)], 100m);

        var full = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");
        await using (var content = await full.Content.ReadAsStreamAsync())
        {
            using var workbook = new XLWorkbook(content);
            Assert.Equal("All factories", workbook.Worksheet("Monthly Bill Report").Cell("E2").GetString());
        }

        var unknown = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf?factoryCode=NOPE");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Vas_sheet_is_added_to_the_excel_report_only_when_asked_for()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow("761499101", actualBill: 10m)], 10m);

        async Task<string[]> Sheets(string query)
        {
            var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var workbook = new XLWorkbook(await response.Content.ReadAsStreamAsync());
            return workbook.Worksheets.Select(sheet => sheet.Name).ToArray();
        }

        Assert.Equal(["Monthly Bill Report"], await Sheets(string.Empty));
        Assert.Equal(["Monthly Bill Report", "VAS"], await Sheets("?includeVas=true"));
    }

    [Fact]
    public async Task Report_totals_the_sim_pool_cost_of_numbers_with_no_holder()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499101", actualBill: 10m),
            ValidRow("761499102", responsibility: Responsibility.ByCompany, actualBill: 30m) with { Epf = "POOL", EmployeeName = "SIM Pool (Unassigned)", FinalDeduction = 0m, IsPooled = true },
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 40m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var content = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var sheet = workbook.Worksheet("Monthly Bill Report");
        var poolRow = sheet.RowsUsed().Single(row => row.Cell(1).GetString() == "SIM Pool cost (numbers with no holder)");
        Assert.Equal(30m, poolRow.Cell(4).GetValue<decimal>());
        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf")).StatusCode);
    }

    [Fact]
    public async Task Report_shows_the_name_with_initials_from_the_employee_record()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499101", actualBill: 10m) with { EmployeeName = "PUSSELLAGE DINESH PUSHPAKUMARA GUNAWANTHA", NameWithInitials = "P.D.P. GUNAWANTHA" },
            ValidRow("761499102", actualBill: 20m) with { EmployeeName = "SAMAN PERERA" },
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 30m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var content = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var data = workbook.Worksheet("Monthly Bill Report").Table("MonthlyBillReportTable").DataRange!;
        Assert.Equal("P.D.P. GUNAWANTHA", data.Rows().Single(row => row.Cell(2).GetString() == "761499101").Cell(4).GetString());
        Assert.Equal("SAMAN PERERA", data.Rows().Single(row => row.Cell(2).GetString() == "761499102").Cell(4).GetString());   // no initials: full name
        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf")).StatusCode);
    }

    [Fact]
    public async Task Report_can_be_filtered_by_section()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499101", actualBill: 10m) with { Section = "Infrastructure", SubSection = "Network" },
            ValidRow("761499102", actualBill: 20m),
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 30m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel?sectionCode=INF");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Mobile_Bill_Report_2026_08_Infrastructure.xlsx", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        await using var content = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(content);
        var sheet = workbook.Worksheet("Monthly Bill Report");
        Assert.Equal("Infrastructure", sheet.Cell("H3").GetString());   // by name: section codes are not shown
        var only = Assert.Single(sheet.Table("MonthlyBillReportTable").DataRange!.Rows());
        Assert.Equal("761499101", only.Cell(2).GetString());
        // Section and Sub Section are filters only; they are not report columns.
        Assert.DoesNotContain(sheet.Row(5).CellsUsed(), cell => cell.GetString() is "Section" or "Sub Section");

        var pdf = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf?sectionCode=INF");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel?sectionCode=NOPE")).StatusCode);
    }

    [Fact]
    public async Task Report_can_be_filtered_by_category_and_by_factory_and_category_together()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499101", actualBill: 10m),                                                   // Factory A, Manager
            ValidRow("761499102", actualBill: 20m) with { Category = "Staff" },                       // Factory A, Staff
            ValidRow("761499103", actualBill: 30m) with { Factory = "Factory B", Category = "Staff" } // Factory B, Staff
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 60m);

        async Task<(string FileName, string[] Mobiles, decimal Total, string Category)> Excel(string query)
        {
            var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel?{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition!.FileName!.Trim('"');
            await using var content = await response.Content.ReadAsStreamAsync();
            using var workbook = new XLWorkbook(content);
            var sheet = workbook.Worksheet("Monthly Bill Report");
            var table = sheet.Table("MonthlyBillReportTable");
            var mobiles = table.DataRange!.Rows().Select(row => row.Cell(2).GetString()).Where(value => value.Length > 0).ToArray();
            return (name, mobiles, sheet.Cell(table.RangeAddress.LastAddress.RowNumber + 1, 13).GetValue<decimal>(), sheet.Cell("H2").GetString());
        }

        var staff = await Excel("categoryCode=STF");
        Assert.Equal(["761499102", "761499103"], staff.Mobiles);
        Assert.Equal(50m, staff.Total);
        Assert.Equal("Staff", staff.Category);
        Assert.Equal("Mobile_Bill_Report_2026_08_Staff.xlsx", staff.FileName);

        var both = await Excel("factoryCode=FB&categoryCode=STF");
        Assert.Equal(["761499103"], both.Mobiles);
        Assert.Equal(30m, both.Total);
        Assert.Equal("Mobile_Bill_Report_2026_08_FB_Staff.xlsx", both.FileName);

        var pdf = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf?factoryCode=FAC&categoryCode=STF");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        using var document = UglyToad.PdfPig.PdfDocument.Open(await pdf.Content.ReadAsByteArrayAsync());
        var text = string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        Assert.Contains("761499102", text);
        Assert.DoesNotContain("761499101", text);
        Assert.DoesNotContain("761499103", text);
        Assert.Contains("Category: Staff", text);
        Assert.DoesNotContain("(STF)", text);

        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf?categoryCode=NOPE")).StatusCode);

        // Several categories at once: every bill in any of them.
        var many = await Excel("categoryCode=CAT&categoryCode=STF");
        Assert.Equal(["761499101", "761499102", "761499103"], many.Mobiles);
        Assert.Equal(60m, many.Total);
        Assert.Equal("Manager, Staff", many.Category);
        Assert.Equal("Mobile_Bill_Report_2026_08_Manager-Staff.xlsx", many.FileName);

        var manyWithFactory = await Excel("factoryCode=FAC&categoryCode=CAT&categoryCode=STF");
        Assert.Equal(["761499101", "761499102"], manyWithFactory.Mobiles);

        // Several factories at once, combined with several categories.
        var manyFactories = await Excel("factoryCode=FAC&factoryCode=FB&categoryCode=STF");
        Assert.Equal(["761499102", "761499103"], manyFactories.Mobiles);
        Assert.Equal(50m, manyFactories.Total);
        Assert.Equal("Mobile_Bill_Report_2026_08_FAC-FB_Staff.xlsx", manyFactories.FileName);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf?factoryCode=FAC&factoryCode=NOPE")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel?categoryCode=STF&categoryCode=NOPE")).StatusCode);
    }

    [Fact]
    public async Task Reconciliation_failure_blocks_export()
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed,
            [ValidRow(actualBill: 100m), ValidRow("768791861", null, 5m, status: MonthlyBillStatus.Excluded, assessed: false)],
            106m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Sample_report_reference_exports_258_rows_and_exact_actual_bill_total()
    {
        using var fixture = new ReportApiFixture();
        var rows = ReadSampleReportRows();
        Assert.Equal(258, rows.Count);
        Assert.Equal(390096.74m, rows.Sum(row => row.ActualBill));
        var batchId = await fixture.SeedAsync(BillBatchStatus.Locked, rows, 390096.74m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        using var firstOpen = new XLWorkbook(new MemoryStream(bytes));
        Assert.True(firstOpen.TryGetWorksheet("Monthly Bill Report", out var report));
        var table = report!.Table("MonthlyBillReportTable");
        Assert.Equal(258, table.DataRange!.RowCount());
        var totalsRow = table.RangeAddress.LastAddress.RowNumber + 1;
        Assert.Equal(390096.74m, report.Cell(totalsRow, 13).GetValue<decimal>());

        using var reopened = new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal(390096.74m, reopened.Worksheet("Monthly Bill Report").Cell(totalsRow, 13).GetValue<decimal>());
    }

    [Theory]
    [InlineData(BillBatchStatus.ITReview, HttpStatusCode.Conflict)]
    [InlineData(BillBatchStatus.FinanceApproval, HttpStatusCode.Conflict)]
    [InlineData(BillBatchStatus.Completed, HttpStatusCode.OK)]
    [InlineData(BillBatchStatus.Locked, HttpStatusCode.OK)]
    public async Task Deduction_report_is_available_only_for_completed_or_locked_batches(BillBatchStatus status, HttpStatusCode expected)
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(status, [ValidRow()], 100m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/deduction-excel");

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Deduction_report_lists_each_employee_once_with_the_by_user_deduction_of_all_their_numbers()
    {
        using var fixture = new ReportApiFixture();
        var twoNumbers = Guid.NewGuid();
        var rows = new[]
        {
            ValidRow("740052872", finalDeduction: 100.50m) with { Epf = "211876", NameWithInitials = "B.A.C.S. BALASOORIYA", Designation = "FINANCE EXECUTIVE", Category = "EXECUTIVE", EmployeeId = twoNumbers },
            ValidRow("740052873", finalDeduction: 20.25m) with { Epf = "211876", NameWithInitials = "B.A.C.S. BALASOORIYA", Designation = "FINANCE EXECUTIVE", Category = "EXECUTIVE", EmployeeId = twoNumbers },
            ValidRow("740109589", finalDeduction: 50m) with { Epf = "2", EmployeeName = "Y.R.Y.N. SAMARASINHGHE", Designation = "FACTORY MANAGER", Category = "MANAGERIAL" },
            ValidRow("740120380", finalDeduction: 40m) with { Epf = "300", EmployeeName = "Staff Member", Category = "Staff", Factory = "Factory B" },
            ValidRow("740147546", Responsibility.ByCompany, finalDeduction: 30m) with { Epf = "400" },   // company pays: left out
            ValidRow("740181493", finalDeduction: 0m) with { Epf = "500" },                               // nothing to deduct: left out
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 500m);

        var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/deduction-excel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExcelContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Mobile_Bill_Deduction_2026_08.xlsx", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        using var workbook = new XLWorkbook(await response.Content.ReadAsStreamAsync());
        var sheet = workbook.Worksheet("Mobile Bill Deduction");
        Assert.Equal("Mobile Bill Deduction — August 2026", sheet.Cell("A1").GetString());
        Assert.All(new[] { sheet.Cell("A1"), sheet.Cell(5, 1), sheet.Cell(6, 3), sheet.Cell(9, 9) }, cell => Assert.Equal("Calibri", cell.Style.Font.FontName));
        Assert.Contains("Dialog Telecom", sheet.Cell("A2").GetString());
        Assert.Equal("Filters: None (all employees with a By User deduction)", sheet.Cell("A3").GetString());
        Assert.Equal(["SE NO", "EPF NO.", "EMPLOYEE NAME", "DESIGNATION", "PAYROLL CATEGORY", "SALARY ADVANCE (LKR)", "FESTIVAL ADVANCE (LKR)", "ANNUAL BOI ENTRY PERMIT (LKR)", "MOBILE BILL DEDUCTION (LKR)", "STATUS"],
            Enumerable.Range(1, 10).Select(column => sheet.Cell(5, column).GetString()));

        // Sorted by EPF number; the employee with two numbers is one row with both deductions added.
        Assert.Equal("01", sheet.Cell(6, 1).GetFormattedString());
        Assert.Equal(("2", "Y.R.Y.N. SAMARASINHGHE", "FACTORY MANAGER", "MANAGERIAL", 50m, "By User"), (sheet.Cell(6, 2).GetString(), sheet.Cell(6, 3).GetString(), sheet.Cell(6, 4).GetString(), sheet.Cell(6, 5).GetString(), sheet.Cell(6, 9).GetValue<decimal>(), sheet.Cell(6, 10).GetString()));
        Assert.Equal(("300", 40m), (sheet.Cell(7, 2).GetString(), sheet.Cell(7, 9).GetValue<decimal>()));
        Assert.Equal(("211876", "B.A.C.S. BALASOORIYA", 120.75m), (sheet.Cell(8, 2).GetString(), sheet.Cell(8, 3).GetString(), sheet.Cell(8, 9).GetValue<decimal>()));
        // The advance and BOI permit columns are left empty for payroll.
        Assert.All(Enumerable.Range(6, 3), row => Assert.All(Enumerable.Range(6, 3), column => Assert.True(sheet.Cell(row, column).IsEmpty())));

        Assert.Equal("TOTAL", sheet.Cell(9, 3).GetString());
        Assert.Equal(210.75m, sheet.Cell(9, 9).GetValue<decimal>());
        Assert.Equal("-", sheet.Cell(9, 6).GetFormattedString().Trim());
        Assert.True(sheet.Cell(10, 3).IsEmpty());
    }

    [Fact]
    public async Task Excel_and_pdf_reports_leave_out_numbers_with_a_zero_bill_and_say_how_many()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("761499100", actualBill: 100m),
            ValidRow("761499101", actualBill: 0m, finalDeduction: 0m),
            ValidRow("761499102", actualBill: 0m, finalDeduction: 0m) with { Factory = "Factory B" },
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, rows, 100m);

        foreach (var (query, zeroBills) in new[] { ("", 2), ("?factoryCode=FAC", 1) })
        {
            var excel = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/excel{query}");
            Assert.Equal(HttpStatusCode.OK, excel.StatusCode);
            using (var workbook = new XLWorkbook(await excel.Content.ReadAsStreamAsync()))
            {
                var sheet = workbook.Worksheet("Monthly Bill Report");
                var table = sheet.Table("MonthlyBillReportTable");
                Assert.Equal(["761499100"], table.DataRange!.Rows().Select(row => row.Cell(2).GetString()));
                Assert.Equal(100m, sheet.Cell(table.RangeAddress.LastAddress.RowNumber + 1, 13).GetValue<decimal>());
                var label = sheet.CellsUsed().Single(cell => cell.GetString() == "Numbers with a zero bill (not listed)");
                Assert.Equal(zeroBills, sheet.Cell(label.Address.RowNumber, 4).GetValue<int>());
            }

            var pdf = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/pdf{query}");
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
            using var document = UglyToad.PdfPig.PdfDocument.Open(await pdf.Content.ReadAsByteArrayAsync());
            var text = string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
            Assert.Contains("761499100", text);
            Assert.DoesNotContain("761499101", text);
            Assert.DoesNotContain("761499102", text);
            Assert.Contains($"Numbers with a zero bill (not listed) {zeroBills}", text);
        }
    }

    // The web app is on another origin: the browser only lets it read the file name if Content-Disposition is exposed.
    [Theory]
    [InlineData("excel")]
    [InlineData("pdf")]
    [InlineData("deduction-excel")]
    public async Task Report_downloads_expose_their_file_name_to_the_web_app(string format)
    {
        using var fixture = new ReportApiFixture();
        var batchId = await fixture.SeedAsync(BillBatchStatus.Completed, [ValidRow()], 100m);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/billing/{batchId}/{format}");
        request.Headers.Add("Origin", "http://localhost:5173");

        var response = await fixture.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains("Content-Disposition", response.Headers.GetValues("Access-Control-Expose-Headers").SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Deduction_report_follows_the_screen_filters()
    {
        using var fixture = new ReportApiFixture();
        var rows = new[]
        {
            ValidRow("740052872", finalDeduction: 10m) with { Epf = "100" },
            ValidRow("740120380", finalDeduction: 40m) with { Epf = "300", Category = "Staff", Factory = "Factory B" },
            ValidRow("740147546", Responsibility.ByCompany, finalDeduction: 30m) with { Epf = "400" },
        };
        var batchId = await fixture.SeedAsync(BillBatchStatus.Locked, rows, 500m);
        async Task<(string? FileName, IXLWorksheet Sheet, XLWorkbook Book)> Download(string query)
        {
            var response = await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/deduction-excel?{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var book = new XLWorkbook(await response.Content.ReadAsStreamAsync());
            return (response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), book.Worksheet(1), book);
        }

        var (factoryFile, factory, factoryBook) = await Download("factoryCode=FB&categoryCode=STF");
        using (factoryBook)
        {
            Assert.Equal("Mobile_Bill_Deduction_2026_08_FB_Staff.xlsx", factoryFile);
            Assert.Equal("Filters: Factory Factory B; Category Staff", factory.Cell("A3").GetString());
            Assert.Equal(("300", "TOTAL", 40m), (factory.Cell(6, 2).GetString(), factory.Cell(7, 3).GetString(), factory.Cell(7, 9).GetValue<decimal>()));
        }

        // Several categories, comma-separated as the Open Report screen sends them: either one matches.
        var (manyFile, many, manyBook) = await Download("categoryCode=CAT,STF");
        using (manyBook)
        {
            Assert.Equal("Mobile_Bill_Deduction_2026_08_Manager-Staff.xlsx", manyFile);
            Assert.Equal("Filters: Category Manager, Staff", many.Cell("A3").GetString());
            Assert.Equal(("100", "300", 50m), (many.Cell(6, 2).GetString(), many.Cell(7, 2).GetString(), many.Cell(8, 9).GetValue<decimal>()));
        }

        var (_, search, searchBook) = await Download("search=740052872&calculatedExcessMin=0.01");
        using (searchBook) Assert.Equal(("100", 10m), (search.Cell(6, 2).GetString(), search.Cell(7, 9).GetValue<decimal>()));

        // Company-paid numbers are never deductions, so asking for By Company gives an empty sheet with a zero total.
        var (_, company, companyBook) = await Download("responsibility=ByCompany");
        using (companyBook) Assert.Equal(("TOTAL", 0m), (company.Cell(6, 3).GetString(), company.Cell(6, 9).GetValue<decimal>()));

        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync($"/api/reports/billing/{batchId}/deduction-excel?calculatedExcessMin=10&calculatedExcessMax=1")).StatusCode);
    }

    private static RowSeed ValidRow(
        string mobile = "761499100",
        Responsibility? responsibility = Responsibility.ByUser,
        decimal actualBill = 100m,
        decimal creditLimit = 50m,
        decimal monthlyRental = 25m,
        decimal variance = -25m,
        decimal finalDeduction = 25m,
        string? remark = null,
        MonthlyBillStatus status = MonthlyBillStatus.Approved,
        bool assessed = true) =>
        new(mobile, "EPF-1", "Employee One", "Manager", "Engineer", "Factory A", "IT", "Sam", creditLimit,
            monthlyRental, actualBill, variance, finalDeduction, responsibility, remark, status, assessed ? GeneratedAt : null);

    private static IReadOnlyList<RowSeed> ReadSampleReportRows()
    {
        using var workbook = new XLWorkbook(FindSample("sample-report.xlsx"));
        var sheet = workbook.Worksheet("Master- August1");
        var rows = new List<RowSeed>();
        for (var rowNumber = 5; rowNumber <= 262; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            var responsibility = row.Cell(15).GetString().Contains("Company", StringComparison.OrdinalIgnoreCase)
                ? Responsibility.ByCompany
                : Responsibility.ByUser;
            rows.Add(new RowSeed(
                row.Cell(2).GetFormattedString(),
                string.IsNullOrWhiteSpace(row.Cell(3).GetFormattedString()) ? $"TEST-LEGACY-{rowNumber}" : row.Cell(3).GetFormattedString(),
                row.Cell(4).GetString(),
                row.Cell(5).GetString(), row.Cell(6).GetString(), row.Cell(7).GetString(), row.Cell(8).GetString(),
                row.Cell(9).GetString(), row.Cell(10).GetValue<decimal>(), row.Cell(11).GetValue<decimal>(),
                row.Cell(12).GetValue<decimal>(), row.Cell(13).GetValue<decimal>(), 0m, responsibility, null,
                MonthlyBillStatus.Approved, GeneratedAt));
        }
        return rows;
    }

    private static string FindSample(string fileName)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "docs", "samples", fileName);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"Could not locate docs/samples/{fileName}.");
    }

    private sealed record RowSeed(
        string MobileNumber, string Epf, string EmployeeName, string Category, string Designation, string Factory,
        string Department, string CallingName, decimal CreditLimit, decimal MonthlyRental, decimal ActualBill,
        decimal Variance, decimal FinalDeduction, Responsibility? Responsibility, string? Remark,
        MonthlyBillStatus Status, DateTimeOffset? AssessedAt, string? Section = null, string? SubSection = null, bool IsPooled = false, string? NameWithInitials = null, Guid? EmployeeId = null);

    private sealed class ReportApiFixture : IDisposable
    {
        private readonly WebApplicationFactory<Program> factory;
        public HttpClient Client { get; }

        public ReportApiFixture()
        {
            var databaseName = $"billing-report-{Guid.NewGuid():N}";
            factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<MobileBillDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<MobileBillDbContext>>();
                services.RemoveAll<MobileBillDbContext>();
                services.AddDbContext<MobileBillDbContext>(options => options.UseInMemoryDatabase(databaseName));
                services.RemoveAll<IClock>();
                services.AddSingleton<IClock>(new FixedClock(GeneratedAt));
            }));
            Client = factory.CreateClient();
            // Read endpoints need a signed-in user; any role may read.
            TestAuth.Authorize(Client, MobileBill.Domain.Enums.UserRole.Cfo);
        }

        public async Task<Guid> SeedAsync(BillBatchStatus status, IReadOnlyCollection<RowSeed> rows, decimal? calculatedGrandTotal, IReadOnlyCollection<(string Mobile, decimal Amount)>? unmatchedLines = null)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MobileBillDbContext>();
            var provider = new TelecomProvider { Code = "DIALOG", Name = "Dialog Telecom" };
            var batch = new BillBatch
            {
                ProviderId = provider.Id, Provider = provider, CorporateCode = "PR48799679", BillingYear = 2026,
                BillingMonth = 8, Status = status, CalculatedGrandTotal = calculatedGrandTotal,
                ValidationLevel = ValidationLevel.StructuralOnly
            };
            db.AddRange(provider, batch, new Factory { Code = "FAC", Name = "Factory A" }, new Factory { Code = "FB", Name = "Factory B" }, new EmployeeCategory { Code = "CAT", Name = "Manager" }, new EmployeeCategory { Code = "STF", Name = "Staff" },
                new Department { Code = "DEP", Name = "Department" }, new Section { Code = "INF", Name = "Infrastructure", DepartmentCode = "DEP" });
            foreach (var row in rows)
            {
                var line = new BillLine
                {
                    BillBatchId = batch.Id, MobileNumber = row.MobileNumber, RawText = row.MobileNumber,
                    PageNumber = 1, ExtractionStatus = BillLineExtractionStatus.Extracted, TotalDueAmount = row.ActualBill
                };
                db.Add(line);
                var employeeId = row.EmployeeId ?? Guid.NewGuid();
                if (row.NameWithInitials is not null && db.Employees.Local.All(employee => employee.Id != employeeId))
                    db.Add(new Employee { Id = employeeId, EPF = row.Epf, FullName = row.EmployeeName, NameWithInitials = row.NameWithInitials, CategoryCode = "CAT", DesignationCode = "DES", FactoryCode = "FAC", DepartmentCode = "DEP" });
                db.Add(new MonthlyBill
                {
                    EmployeeId = employeeId, MobileAccountId = Guid.NewGuid(), BillLineId = line.Id,
                    CreditLimit = row.CreditLimit, MonthlyRental = row.MonthlyRental, ActualBill = row.ActualBill,
                    Variance = row.Variance, CalculatedExcess = 999.88m, FinalDeduction = row.FinalDeduction,
                    Responsibility = row.Responsibility, AssessedAt = row.AssessedAt, AssessedBy = row.AssessedAt is null ? null : "dev-user",
                    Remark = row.Remark, Status = row.Status, EmployeeEpfSnapshot = row.Epf,
                    EmployeeNameSnapshot = row.EmployeeName, CallingNameSnapshot = row.CallingName,
                    CategoryCodeSnapshot = row.Category == "Staff" ? "STF" : "CAT", CategoryNameSnapshot = row.Category,
                    DesignationCodeSnapshot = "DES", DesignationNameSnapshot = row.Designation,
                    FactoryCodeSnapshot = row.Factory == "Factory B" ? "FB" : "FAC", FactoryNameSnapshot = row.Factory,
                    DepartmentCodeSnapshot = "DEP", DepartmentNameSnapshot = row.Department,
                    SectionCodeSnapshot = row.Section == "Infrastructure" ? "INF" : null, SectionNameSnapshot = row.Section,
                    SubSectionNameSnapshot = row.SubSection, IsPooled = row.IsPooled,
                    MobileNumberSnapshot = row.MobileNumber,
                    EntitlementEffectiveFromSnapshot = new DateOnly(2026, 1, 1)
                });
            }
            foreach (var (mobile, amount) in unmatchedLines ?? [])
            {
                var line = new BillLine
                {
                    BillBatchId = batch.Id, MobileNumber = mobile, RawText = mobile,
                    PageNumber = 1, ExtractionStatus = BillLineExtractionStatus.Extracted, TotalDueAmount = amount
                };
                db.Add(line);
                db.Add(new BillException
                {
                    BillBatchId = batch.Id, BillLineId = line.Id, ExceptionType = BillExceptionType.MOBILE_NOT_FOUND,
                    Severity = BillExceptionSeverity.Blocking, Status = BillExceptionStatus.Open,
                    Description = "Unresolved matching exception"
                });
            }
            await db.SaveChangesAsync();
            return batch.Id;
        }

        public void Dispose()
        {
            Client.Dispose();
            factory.Dispose();
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}
