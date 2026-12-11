using System.Linq;
using System.Threading.Tasks;
using PdfEngine.Vector.Accessibility;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>
/// PDF/A level A (1a, 2a, 3a): the tagged-structure rules of PDF/A-1 6.8 and PDF/A-2 6.7, numbered
/// as veraPDF's PDFA-1A and PDFA-2A profiles number them, and conversion that tags the document first.
/// </summary>
public class PdfALevelATests
{
    private const string Helv = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private static byte[] Untagged()
    {
        var b = new VectorPdfBuilder();
        int font = b.Add(Helv);
        b.AddPage("BT /F1 24 Tf 72 700 Td (Annual report) Tj ET BT /F1 11 Tf 72 660 Td (The year went well for everyone.) Tj ET",
            $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 612 792]");
        return b.Build();
    }

    /// <summary>A tagged page whose paragraph has type <paramref name="type"/>, with a role map and languages.</summary>
    private static byte[] Tagged(string type, string roleMap = "", string catalogLang = "(en-US)", string elementLang = "", bool marked = true)
    {
        var b = new VectorPdfBuilder();
        int font = b.Add(Helv);
        int page = b.AddPage("/P <</MCID 0>> BDC BT /F1 11 Tf 72 700 Td (Tagged text.) Tj ET EMC",
            $"<< /Font << /F1 {font} 0 R >> >>", "[0 0 612 792]", "/StructParents 0");
        int p = b.Add($"<< /Type /StructElem /S /{type} /Pg {page} 0 R /K 0 {(elementLang.Length > 0 ? "/Lang " + elementLang : "")} >>");
        int doc = b.Add($"<< /Type /StructElem /S /Document /K [{p} 0 R] >>");
        int tree = b.Add($"<< /Type /StructTreeRoot /K {doc} 0 R /ParentTree << /Nums [0 [{p} 0 R]] >> {(roleMap.Length > 0 ? "/RoleMap << " + roleMap + " >>" : "")} >>");
        b.WithCatalog($"{(marked ? "/MarkInfo << /Marked true >>" : "")} /StructTreeRoot {tree} 0 R /Lang {catalogLang}");
        return b.Build();
    }

    private static async Task<string[]> Rules(byte[] pdf, PdfAFlavor flavor)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        var report = PdfAValidator.Validate(doc, pdf, flavor);
        Assert.Equal(flavor, report.Flavor);
        return report.Issues.Select(i => i.RuleId).Distinct().ToArray();
    }

    [Fact]
    public async Task Untagged_FailsLevelA_ButNotLevelB()
    {
        var pdf = Untagged();
        var a2 = await Rules(pdf, PdfAFlavor.A2a);
        Assert.Contains("6.7.2.2-1", a2);
        Assert.Contains("6.7.3.3-1", a2);
        var a1 = await Rules(pdf, PdfAFlavor.A1a);
        Assert.Contains("6.8.2.2-1", a1);
        Assert.Contains("6.8.3.3-1", a1);
        Assert.DoesNotContain(await Rules(pdf, PdfAFlavor.A2b), r => r.StartsWith("6.7.", System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task StructureTypes_AreStandardOrMapped()
    {
        Assert.DoesNotContain(await Rules(Tagged("P"), PdfAFlavor.A2a), r => r.StartsWith("6.7.", System.StringComparison.Ordinal));
        Assert.DoesNotContain(await Rules(Tagged("Para", "/Para /P"), PdfAFlavor.A2a), r => r.StartsWith("6.7.3", System.StringComparison.Ordinal));
        Assert.Contains("6.7.3.4-1", await Rules(Tagged("Para"), PdfAFlavor.A2a));
        Assert.Contains("6.8.3.4-1", await Rules(Tagged("Para"), PdfAFlavor.A1a));
        Assert.Contains("6.7.3.4-2", await Rules(Tagged("Para", "/Para /Body /Body /Para"), PdfAFlavor.A2a));
        Assert.Contains("6.7.3.4-3", await Rules(Tagged("P", "/P /Body"), PdfAFlavor.A2a));
        // THead is standard in ISO 32000-1, not in PDF 1.4.
        Assert.DoesNotContain("6.7.3.4-1", await Rules(Tagged("THead"), PdfAFlavor.A2a));
        Assert.Contains("6.8.3.4-1", await Rules(Tagged("THead"), PdfAFlavor.A1a));
        Assert.Contains("6.7.2.2-1", await Rules(Tagged("P", marked: false), PdfAFlavor.A2a));
    }

    [Fact]
    public async Task LanguageTags_AreWellFormed()
    {
        Assert.Contains("6.7.4-1", await Rules(Tagged("P", catalogLang: "(en_US)"), PdfAFlavor.A2a));
        Assert.Contains("6.7.4-1", await Rules(Tagged("P", elementLang: "(fr CA)"), PdfAFlavor.A2a));
        // Digits after the first subtag: RFC 3066 (PDF/A-2) allows them, RFC 1766 (PDF/A-1) does not.
        Assert.DoesNotContain("6.7.4-1", await Rules(Tagged("P", catalogLang: "(es-419)"), PdfAFlavor.A2a));
        Assert.Contains("6.8.4-1", await Rules(Tagged("P", catalogLang: "(es-419)"), PdfAFlavor.A1a));
        Assert.DoesNotContain("6.7.4-1", await Rules(Tagged("P", catalogLang: "()"), PdfAFlavor.A2a));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Convert_TagsAndClaimsLevelA(int part)
    {
        var flavor = new PdfAFlavor(part, PdfAConformance.A);
        var pdf = Untagged();
        PdfAConversionResult result;
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
            result = PdfAConverter.Convert(doc, pdf, new PdfAConversionOptions { Flavor = flavor, Tagging = new PdfAutoTagOptions { Language = "en-US" } });

        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues));
        Assert.Contains(result.Changes, c => c.StartsWith("Tagged the document", System.StringComparison.Ordinal));
        using var converted = await PdfVectorDocument.OpenAsync(result.Bytes);
        Assert.Equal(flavor, PdfAValidator.ClaimedFlavor(converted));
        Assert.True(PdfAutoTagger.IsTagged(converted));
    }

    [Fact]
    public async Task Convert_KeepsExistingTags_AndMarksThem()
    {
        var pdf = Tagged("P", marked: false);
        PdfAConversionResult result;
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
            result = PdfAConverter.Convert(doc, pdf, new PdfAConversionOptions { Flavor = PdfAFlavor.A2a });
        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues));
        Assert.DoesNotContain(result.Changes, c => c.StartsWith("Tagged the document", System.StringComparison.Ordinal));
        Assert.Contains(result.Changes, c => c.StartsWith("Marked the document as tagged", System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task Convert_ToLevelU_ClaimsU()
    {
        var pdf = Untagged();
        PdfAConversionResult result;
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
            result = PdfAConverter.Convert(doc, pdf, new PdfAConversionOptions { Flavor = PdfAFlavor.A2u });
        using var converted = await PdfVectorDocument.OpenAsync(result.Bytes);
        Assert.Equal(PdfAFlavor.A2u, PdfAValidator.ClaimedFlavor(converted));
    }
}
