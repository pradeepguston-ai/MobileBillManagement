using MobileBill.Infrastructure.Reports;
using PdfSharp.Fonts;

namespace MobileBill.UnitTests.Reports;

// On Linux (the Docker image) the PDF report uses the Liberation Sans fonts built into the Infrastructure assembly, not system fonts.
public sealed class ReportFontsTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void The_built_in_resolver_gives_a_truetype_font_for_every_style(bool bold, bool italic)
    {
        var type = typeof(PdfBillingReportService).Assembly.GetType("MobileBill.Infrastructure.Reports.ReportFonts+EmbeddedFontResolver", throwOnError: true)!;
        var resolver = (IFontResolver)Activator.CreateInstance(type, nonPublic: true)!;

        var face = resolver.ResolveTypeface("Arial", bold, italic)!;
        var font = resolver.GetFont(face.FaceName)!;

        Assert.True(font.Length > 100_000);
        Assert.Equal(new byte[] { 0, 1, 0, 0 }, font[..4]); // TrueType signature
    }
}
