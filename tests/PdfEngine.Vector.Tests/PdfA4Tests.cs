using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PdfEngine.Pdfium;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>
/// PDF/A-4 (ISO 19005-4:2020): the validator reports under the PDF/A-4 clauses (veraPDF's numbering),
/// leaves out what PDF/A-4 dropped, checks what it added; the converter writes PDF 2.0 that passes.
/// </summary>
public class PdfA4Tests
{
    private const string Helv = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    /// <summary>Every rule of veraPDF's PDF/A-4 profile, and 6.1-0 for a part that could not be checked.</summary>
    private static readonly HashSet<string> Part4RuleIds = new(StringComparer.Ordinal)
    {
        "6.1-0",
        "6.1.2-1", "6.1.2-2", "6.1.3-1", "6.1.3-2", "6.1.3-3", "6.1.3-4", "6.1.3-5", "6.1.4-1", "6.1.5-1", "6.1.5-2", "6.1.6.1-1", "6.1.6.1-2",
        "6.1.6.2-1", "6.1.7-1", "6.1.8-1", "6.1.9-1", "6.1.9-2", "6.1.11-1", "6.1.12-1", "6.2.2-1", "6.2.2-2", "6.2.2-3", "6.2.3-1", "6.2.3-2",
        "6.2.3-3", "6.2.3-4", "6.2.4.2-1", "6.2.4.2-2", "6.2.4.2-3", "6.2.4.3-2", "6.2.4.3-3", "6.2.4.3-4", "6.2.4.4-1", "6.2.4.4-2", "6.2.4.6-1",
        "6.2.5-1", "6.2.5-2", "6.2.5-3", "6.2.5-4", "6.2.5-5", "6.2.7.1-1", "6.2.7.1-2", "6.2.7.1-3", "6.2.7.1-4", "6.2.7.1-5", "6.2.7.3-1",
        "6.2.7.3-2", "6.2.7.3-3", "6.2.7.3-4", "6.2.7.3-5", "6.2.8.1-1", "6.2.8.2-1", "6.2.9-1", "6.2.9-2", "6.2.10.2-1", "6.2.10.2-2", "6.2.10.2-3",
        "6.2.10.2-4", "6.2.10.2-5", "6.2.10.2-6", "6.2.10.2-7", "6.2.10.3.1-1", "6.2.10.3.2-1", "6.2.10.3.3-1", "6.2.10.3.3-2", "6.2.10.3.3-3",
        "6.2.10.4.1-1", "6.2.10.4.1-2", "6.2.10.5-1", "6.2.10.6-1", "6.2.10.6-2", "6.2.10.6-3", "6.2.10.6-4", "6.2.10.7-1", "6.2.10.8-1", "6.2.10.9-1",
        "6.3.1-1", "6.3.2-1", "6.3.2-2", "6.3.3-1", "6.3.3-2", "6.3.3-3", "6.3.3-4", "6.4.1-1", "6.4.1-2", "6.4.2-1", "6.4.2-2", "6.6.1-1", "6.6.1-2",
        "6.6.3-1", "6.7.2.1-1", "6.7.2.1-2", "6.7.2.1-3", "6.7.2.1-4", "6.7.2.1-5", "6.7.3-1", "6.7.3-2", "6.7.3-3", "6.7.3-4", "6.7.3-5", "6.7.3-6",
        "6.9-1", "6.9-2", "6.9-3", "6.9-4", "6.10-1", "6.10-2", "6.10-3", "6.11-1", "6.11-2", "6.12-1",
    };

    /// <summary>An ordinary document: an unembedded font, RGB colour, a JavaScript open action, a sticky note without an appearance, document information.</summary>
    private static byte[] Ordinary()
    {
        var b = new VectorPdfBuilder();
        int font = b.Add(Helv);
        int js = b.Add("<< /S /JavaScript /JS (app.alert\\(1\\)) >>");
        int note = b.Add("<< /Type /Annot /Subtype /Text /Rect [300 300 320 320] /Contents (Check this) /C [1 1 0] >>");
        int info = b.Add("<< /Title (Archive) /Producer (Test) >>");
        b.AddPage("0.2 0.4 0.8 rg 40 500 200 100 re f BT /F1 18 Tf 0 0 0 rg 40 700 Td (Archive me) Tj ET",
            $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 612 792]", extra: $"/Annots [{note} 0 R]");
        b.WithCatalog($"/OpenAction {js} 0 R");
        b.WithTrailer($"/Info {info} 0 R");
        return b.Build();
    }

    private static async Task<PdfAReport> Validate(byte[] pdf, PdfAFlavor? flavour = null)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfAValidator.Validate(doc, pdf, flavour);
    }

    private static async Task<PdfAConversionResult> Convert(byte[] pdf, PdfAFlavor flavour)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfAConverter.Convert(doc, pdf, new PdfAConversionOptions { Flavor = flavour });
    }

    private static void OnlyPart4Rules(PdfAReport report)
    {
        var foreign = report.Issues.Select(i => i.RuleId).Where(id => !Part4RuleIds.Contains(id)).Distinct().ToList();
        Assert.True(foreign.Count == 0, "Not PDF/A-4 rules: " + string.Join(", ", foreign));
    }

    [Theory]
    [InlineData("PDF/A-4", "PDF/A-4")]
    [InlineData("pdfa-4", "PDF/A-4")]
    [InlineData("4", "PDF/A-4")]
    [InlineData("PDF/A-4f", "PDF/A-4f")]
    [InlineData("4F", "PDF/A-4f")]
    [InlineData("PDF/A-4e", null)]
    [InlineData("PDF/A-4b", null)]
    [InlineData("PDF/A-5", null)]
    [InlineData("PDF/A-2u", "PDF/A-2u")]
    public void Flavors_ParseAndPrint(string text, string? expected) =>
        Assert.Equal(expected, PdfAFlavor.Parse(text)?.ToString());

    [Fact]
    public async Task AnOrdinaryDocument_BreaksThePart4Rules_UnderTheirOwnNumbers()
    {
        var report = await Validate(Ordinary(), PdfAFlavor.A4);
        Assert.Equal(PdfAFlavor.A4, report.Flavor);
        OnlyPart4Rules(report);
        var rules = report.Issues.Select(i => i.RuleId).ToHashSet();
        Assert.Contains("6.1.2-1", rules);       // a PDF 1.x header
        Assert.Contains("6.1.3-4", rules);       // document information without /PieceInfo
        Assert.Contains("6.1.3-5", rules);       // ... with entries other than /ModDate
        Assert.Contains("6.7.2.1-1", rules);     // no XMP metadata
        Assert.Contains("6.2.4.3-2", rules);     // DeviceRGB without an output intent
        Assert.Contains("6.2.10.4.1-1", rules);  // Helvetica not embedded
        Assert.Contains("6.3.3-1", rules);       // an annotation without an appearance
        Assert.Contains("6.3.2-1", rules);       // an annotation without flags
        Assert.DoesNotContain("6.6.1-1", rules); // PDF/A-4 allows JavaScript
    }

    [Fact]
    public async Task TheRulesPdfA4Adds_AreChecked()
    {
        var b = new VectorPdfBuilder();
        int font = b.Add(Helv);
        int launch = b.Add("<< /S /Launch /F (calc.exe) >>");
        int named = b.Add("<< /S /Named /N /Print >>");
        int note = b.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [10 10 50 50] /AA << /PO {named} 0 R >> >>");
        int widget = b.Add($"<< /Type /Annot /Subtype /Widget /F 4 /Rect [60 10 90 40] /FT /Tx /T (f) /A {launch} 0 R >>");
        int attachment = b.Add("<< /Type /Annot /Subtype /FileAttachment /F 4 /Rect [100 10 120 30] >>");
        int gs = b.Add("<< /Type /ExtGState /HTO [0 0] >>");
        int span = b.Add("<< /Type /StructElem /S /Span /ActualText <FEFFE000> >>");
        int alt = b.Add("<< /Names [] >>");
        b.AddPage("/GS0 gs BT /F1 12 Tf 40 700 Td (Hello) Tj ET", $"<< /Font << /F1 {font} 0 R >> /ExtGState << /GS0 {gs} 0 R >> >>",
            mediaBox: "[0 0 612 792]", extra: $"/Annots [{note} 0 R {widget} 0 R {attachment} 0 R] /AA << /O {named} 0 R >>");
        b.WithCatalog($"/Version /1.7 /Requirements [] /Perms << /UR3 << >> >> /Names << /AlternatePresentations {alt} 0 R >> /AcroForm << /Fields [{widget} 0 R] >> /Extra {span} 0 R");
        byte[] pdf = b.Build();

        var report = await Validate(pdf, PdfAFlavor.A4);
        OnlyPart4Rules(report);
        var rules = report.Issues.Select(i => i.RuleId).ToHashSet();
        Assert.Contains("6.1.12-1", rules);     // the catalog says PDF 1.7
        Assert.Contains("6.12-1", rules);       // /Requirements
        Assert.Contains("6.1.11-1", rules);     // /UR3 permissions
        Assert.Contains("6.11-1", rules);       // alternate presentations
        Assert.Contains("6.6.3-1", rules);      // page /O and annotation /PO additional actions
        Assert.Contains("6.6.1-1", rules);      // a Launch action
        Assert.Contains("6.6.1-2", rules);      // the Print named action
        Assert.Contains("6.4.1-1", rules);      // a widget with /A
        Assert.Contains("6.3.1-1", rules);      // a file attachment annotation (only PDF/A-4f has them)
        Assert.Contains("6.2.5-3", rules);      // /HTO
        Assert.Contains("6.2.10.8-1", rules);   // a private-use character in /ActualText

        // PDF/A-4f allows the file attachment annotation.
        var f = await Validate(pdf, PdfAFlavor.A4f);
        Assert.DoesNotContain(f.Issues, i => i.RuleId == "6.3.1-1");
    }

    [Fact]
    public async Task Converting_GivesValidPdfA4_AsPdf20()
    {
        byte[] pdf = Ordinary();
        var result = await Convert(pdf, PdfAFlavor.A4);
        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues));
        Assert.Contains(result.Changes, c => c.Contains("Wrote PDF/A-4 identification", StringComparison.Ordinal));
        string text = Encoding.Latin1.GetString(result.Bytes);
        Assert.StartsWith("%PDF-2.0\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/Info ", text[text.LastIndexOf("trailer", StringComparison.Ordinal)..]);

        // It claims what it is, a second check agrees, and the text is still there.
        var again = await Validate(result.Bytes);
        Assert.Equal(PdfAFlavor.A4, again.Claimed);
        Assert.True(again.IsCompliant, string.Join("\n", again.Issues));
        using var engine = new PdfiumEngine();
        await using var doc = await engine.OpenDocumentAsync(result.Bytes, null);
        Assert.Contains("Archive me", await engine.TextService.ExtractPageTextAsync(doc, 1));

        // The same file is not PDF/A-2b: the header and the identification differ.
        var asA2 = await Validate(result.Bytes, PdfAFlavor.A2b);
        Assert.Contains(asA2.Issues, i => i.RuleId == "6.1.2-1");
    }

    [Fact]
    public async Task PdfA4f_KeepsEmbeddedFiles_PdfA4_DoesNot()
    {
        var b = new VectorPdfBuilder();
        int font = b.Add(Helv);
        int data = b.AddStream("/Type /EmbeddedFile", "a,b\n1,2\n");
        int spec = b.Add($"<< /Type /Filespec /F (data.csv) /EF << /F {data} 0 R >> >>");
        int names = b.Add($"<< /Names [(data.csv) {spec} 0 R] >>");
        b.AddPage("BT /F1 12 Tf 40 700 Td (Invoice) Tj ET", $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 612 792]");
        b.WithCatalog($"/Names << /EmbeddedFiles {names} 0 R >>");
        byte[] pdf = b.Build();

        var rules = (await Validate(pdf, PdfAFlavor.A4)).Issues.Select(i => i.RuleId).ToHashSet();
        Assert.Contains("6.9-1", rules);  // no MIME type
        Assert.Contains("6.9-2", rules);  // no /UF
        Assert.Contains("6.9-3", rules);  // not a PDF/A file
        Assert.Contains("6.9-4", rules);  // no /AFRelationship
        Assert.DoesNotContain("6.9-3", (await Validate(pdf, PdfAFlavor.A4f)).Issues.Select(i => i.RuleId));

        var a4 = await Convert(pdf, PdfAFlavor.A4);
        Assert.True(a4.Report.IsCompliant, string.Join("\n", a4.Report.Issues));
        Assert.Contains(a4.Changes, c => c.Contains("Removed embedded files", StringComparison.Ordinal));

        var a4f = await Convert(pdf, PdfAFlavor.A4f);
        Assert.True(a4f.Report.IsCompliant, string.Join("\n", a4f.Report.Issues));
        Assert.Equal(PdfAFlavor.A4f, (await Validate(a4f.Bytes)).Claimed);
        string text = Encoding.Latin1.GetString(a4f.Bytes);
        Assert.Contains("/AFRelationship", text);
        Assert.Contains("/EmbeddedFiles", text);
    }

    [Fact]
    public async Task TheIdentification_NeedsPart4AndRevision2020_AndNoConformanceLetter()
    {
        var result = await Convert(Ordinary(), PdfAFlavor.A2b);
        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues));
        // A PDF/A-2b file checked as PDF/A-4: wrong part, a conformance letter, no revision, the wrong header.
        var rules = (await Validate(result.Bytes, PdfAFlavor.A4)).Issues.Select(i => i.RuleId).ToHashSet();
        Assert.Contains("6.7.3-2", rules);
        Assert.Contains("6.7.3-3", rules);
        Assert.Contains("6.7.3-5", rules);
        Assert.Contains("6.1.2-1", rules);
    }
}
