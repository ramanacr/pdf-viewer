using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PdfEngine.Geometry;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Oracle;
using PdfEngine.Vector.PdfA.Xmp;
using PdfEngine.Vector.PrintProduction;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>PDF/X-4 (ISO 15930-7): the check finds what an ordinary document lacks; the conversion writes a file that passes it.</summary>
public class PdfXTests
{
    private const string Helv = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    /// <summary>A CMYK printer profile made here (no third-party profile is committed).</summary>
    private static byte[] CmykProfile()
    {
        var corners = new double[16][];
        for (int i = 0; i < 16; i++)
        {
            int c = i >> 3 & 1, m = i >> 2 & 1, y = i >> 1 & 1, k = i & 1;
            corners[i] = [Math.Max(95 - 30 * c - 35 * m - 8 * y - 40 * k, 5), -35 * c + 60 * m - 5 * y, -45 * c - 5 * m + 80 * y];
        }
        return IccProfileBuilder.TwoPointCmyk(corners);
    }

    /// <summary>An unembedded font, RGB and CMYK colour, a script, a printable note, a link and document information.</summary>
    private static byte[] Ordinary()
    {
        var b = new VectorPdfBuilder();
        int font = b.Add(Helv);
        int js = b.Add("<< /S /JavaScript /JS (app.alert\\(1\\)) >>");
        int note = b.Add("<< /Type /Annot /Subtype /Square /Rect [300 300 360 360] /F 4 /C [1 0 0] /BS << /W 4 >> >>");
        int link = b.Add("<< /Type /Annot /Subtype /Link /Rect [40 690 200 720] /Border [0 0 0] /A << /S /URI /URI (https://example.com/) >> >>");
        int info = b.Add("<< /Title (Brochure) /Producer (Test) >>");
        b.AddPage("0.2 0.4 0.8 rg 40 500 200 100 re f 0 1 0 0 k 300 500 100 100 re f BT /F1 18 Tf 0 0 0 rg 40 700 Td (Print me) Tj ET",
            $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 612 792]", extra: $"/Annots [{note} 0 R {link} 0 R]");
        b.WithCatalog($"/OpenAction {js} 0 R");
        b.WithTrailer($"/Info {info} 0 R");
        return b.Build();
    }

    private static async Task<PdfXConversionResult> Convert(byte[] pdf, PdfXConversionOptions? options = null)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfXConverter.Convert(doc, pdf, options ?? new PdfXConversionOptions { OutputProfile = CmykProfile(), OutputConditionIdentifier = "FOGRA39" });
    }

    [Fact]
    public async Task AnOrdinaryDocument_IsNotPdfX4()
    {
        byte[] pdf = Ordinary();
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        var report = PdfXValidator.Validate(doc, pdf);
        Assert.False(report.IsCompliant);
        Assert.Null(report.Claimed);
        var rules = report.Issues.Select(i => i.Rule).ToHashSet();
        Assert.Contains("file-header", rules);   // %PDF-1.7
        Assert.Contains("output-intent", rules);
        Assert.Contains("metadata", rules);
        Assert.Contains("page-boxes", rules);
        Assert.Contains("annotations", rules);   // the printable square
        Assert.Contains("fonts", rules);         // Helvetica is not embedded
    }

    [Fact]
    public async Task Convert_WritesPdfX4_ThatPassesTheCheck()
    {
        var result = await Convert(Ordinary());
        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues));
        Assert.Equal("PDF/X-4", result.Report.Claimed);
        Assert.StartsWith("%PDF-1.6", Encoding.Latin1.GetString(result.Bytes, 0, 8));
        Assert.Contains(result.Changes, c => c.StartsWith("Added a GTS_PDFX output intent", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Changes, c => c.Contains("PDF/A-2b", StringComparison.Ordinal));

        using var doc = await PdfVectorDocument.OpenAsync(result.Bytes);
        var r = doc.Resolver;
        // One output intent, GTS_PDFX, with the profile embedded.
        var intents = Assert.IsType<PdfArray>(r.Resolve(doc.Catalog["OutputIntents"]));
        var intent = Assert.IsType<PdfDictionary>(r.Resolve(Assert.Single(intents.Items)));
        Assert.Equal("GTS_PDFX", intent.GetName("S"));
        Assert.Equal("FOGRA39", Assert.IsType<PdfString>(r.Resolve(intent["OutputConditionIdentifier"])).AsDecodedString());
        Assert.Equal(CmykProfile(), r.DecodeStream(Assert.IsType<PdfStream>(r.Resolve(intent["DestOutputProfile"]))));
        Assert.Null(doc.Catalog["OpenAction"]);
        // The page is trimmed to its media box; the printable square was drawn into the page, the link no longer prints.
        var page = doc.PageTree.Pages[0].Dictionary;
        Assert.Equal(new double[] { 0, 0, 612, 792 }, Assert.IsType<PdfArray>(r.Resolve(page["TrimBox"])).Items.Select(i => r.Resolve(i)!.TryGetNumber(out double v) ? v : double.NaN));
        var annots = (r.Resolve(page["Annots"]) as PdfArray)?.Items.Select(r.Resolve).OfType<PdfDictionary>().ToList() ?? [];
        Assert.DoesNotContain(annots, a => a.GetName("Subtype") == "Square");
        var link = Assert.Single(annots, a => a.GetName("Subtype") == "Link");
        Assert.Equal(0, (link.GetInteger("F") ?? 0) & 4);
        // The font is embedded.
        var font = Assert.IsType<PdfDictionary>(r.Resolve((r.Resolve((r.Resolve(page["Resources"]) as PdfDictionary)!["Font"]) as PdfDictionary)!["F1"]));
        var descriptor = Assert.IsType<PdfDictionary>(r.Resolve(font["FontDescriptor"]));
        Assert.True(descriptor.ContainsKey("FontFile") || descriptor.ContainsKey("FontFile2") || descriptor.ContainsKey("FontFile3"));
        // Identification: XMP and the document information.
        var xmp = XmpPacket.Parse(r.DecodeStream(Assert.IsType<PdfStream>(r.Resolve(doc.Catalog["Metadata"]))));
        Assert.Null(xmp.Error);
        Assert.Equal("PDF/X-4", xmp.Simple(PdfXConverter.PdfXNamespace, "GTS_PDFXVersion"));
        Assert.Equal("False", xmp.Simple(XmpSchemas.Pdf, "Trapped"));
        Assert.Null(xmp.Get(XmpSchemas.PdfaId, "part"));
        Assert.NotNull(xmp.Get(XmpSchemas.XmpMM, "DocumentID"));
        var info = Assert.IsType<PdfDictionary>(r.Resolve(doc.XrefTable.Trailer!["Info"]));
        Assert.Equal("PDF/X-4", Assert.IsType<PdfString>(r.Resolve(info["GTS_PDFXVersion"])).AsDecodedString());
        Assert.Equal("False", info.GetName("Trapped"));
        Assert.Equal("Brochure", Assert.IsType<PdfString>(r.Resolve(info["Title"])).AsDecodedString());

        // PDFium opens and draws it; the square (red border) is still on the page.
        using var oracle = new PdfiumOracle(result.Bytes);
        Assert.Equal(1, oracle.PageCount);
        Assert.Equal(16, oracle.FileVersion);
        var (w, h, bgra) = oracle.Render(0);
        int x = 302, y = h - 330; // the square's left border
        int at = (y * w + x) * 4;
        Assert.True(bgra[at + 2] > 150 && bgra[at + 1] < 120, $"expected red at the square's border, got {bgra[at + 2]},{bgra[at + 1]},{bgra[at]}");
    }

    [Fact]
    public async Task Convert_SetsTheTrimAndBleedBoxesAsked()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("0 0 0 1 k 0 0 612 792 re f", mediaBox: "[0 0 612 792]");
        var result = await Convert(b.Build(), new PdfXConversionOptions
        {
            OutputProfile = CmykProfile(),
            TrimBox = new PdfRect(9, 9, 594, 774),
            BleedMargin = 18,
            Title = "Poster",
            Trapped = true,
        });
        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues));
        using var doc = await PdfVectorDocument.OpenAsync(result.Bytes);
        var r = doc.Resolver;
        double[] Box(string name) => Assert.IsType<PdfArray>(r.Resolve(doc.PageTree.Pages[0].Dictionary[name])).Items
            .Select(i => r.Resolve(i)!.TryGetNumber(out double v) ? v : double.NaN).ToArray();
        Assert.Equal(new double[] { 9, 9, 603, 783 }, Box("TrimBox"));
        Assert.Equal(new double[] { 0, 0, 612, 792 }, Box("BleedBox")); // 18 pt of bleed, kept inside the media box
        var xmp = XmpPacket.Parse(r.DecodeStream(Assert.IsType<PdfStream>(r.Resolve(doc.Catalog["Metadata"]))));
        Assert.Equal("True", xmp.Simple(XmpSchemas.Pdf, "Trapped"));
        Assert.Contains("Poster", Encoding.UTF8.GetString(r.DecodeStream(Assert.IsType<PdfStream>(r.Resolve(doc.Catalog["Metadata"])))));
        // Without a description in the profile or an identifier, the condition is "Custom".
        var intent = Assert.IsType<PdfDictionary>(r.Resolve(Assert.IsType<PdfArray>(r.Resolve(doc.Catalog["OutputIntents"])).Items[0]));
        Assert.Equal("Custom", Assert.IsType<PdfString>(r.Resolve(intent["OutputConditionIdentifier"])).AsDecodedString());
    }

    [Fact]
    public async Task TheCheck_FindsRgbColourAgainstACmykPrintingCondition()
    {
        // A GTS_PDFX intent with a CMYK profile, but DeviceRGB colour without a DefaultRGB space.
        var b = new VectorPdfBuilder();
        int profile = b.AddStream("/N 4", CmykProfile());
        int intent = b.Add($"<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Custom) /DestOutputProfile {profile} 0 R >>");
        b.AddPage("1 0 0 rg 10 10 50 50 re f", mediaBox: "[0 0 200 200]", extra: "/TrimBox [0 0 200 200]");
        b.WithCatalog($"/OutputIntents [{intent} 0 R]");
        byte[] pdf = b.Build();
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        var report = PdfXValidator.Validate(doc, pdf);
        var colour = Assert.Single(report.Issues, i => i.Rule == "colour");
        Assert.Equal(1, colour.Page);
        Assert.Contains("DeviceRGB", colour.Message);
        Assert.DoesNotContain(report.Issues, i => i.Rule == "output-intent");
    }

    [Fact]
    public async Task Convert_RefusesAProfileThatIsNotForCmykPrinting()
    {
        byte[] rgb = new IccProfileBuilder("mntr", "RGB ", "XYZ ").Build();
        byte[] pdf = Ordinary();
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        Assert.Throws<ArgumentException>(() => PdfXConverter.Convert(doc, pdf, new PdfXConversionOptions { OutputProfile = rgb }));
    }

    [Fact]
    public void IccDescription_ReadsVersion2Text()
    {
        byte[] text = Encoding.ASCII.GetBytes("Coated test\0");
        var desc = new byte[12 + text.Length + 70];
        Encoding.ASCII.GetBytes("desc").CopyTo(desc, 0);
        desc[11] = (byte)text.Length;
        text.CopyTo(desc, 12);
        byte[] profile = new IccProfileBuilder("prtr", "CMYK", "Lab ").Tag("desc", desc).Build();
        Assert.Equal("Coated test", PdfXConverter.IccDescription(profile));
    }
}
