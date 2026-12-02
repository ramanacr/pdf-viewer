using System;
using System.Linq;
using System.Threading.Tasks;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;
using static PdfEngine.Vector.Tests.ContentEditingTests;

namespace PdfEngine.Vector.Tests;

/// <summary>
/// Paragraph operations in the engine: a paragraph separator in a replacement splits a paragraph into
/// two (or starts a new one below) in the same look and frame, and a replacement that joins the
/// paragraphs after it takes them into its frame, their characters keeping their looks.
/// </summary>
public class ParagraphOperationTests
{
    private const char Break = PdfContentEditor.ParagraphSeparator;

    private static readonly PdfContentEditOptions Options = new()
    {
        Fonts = OperatingSystem.IsWindows() ? SystemFontCatalog.Installed
            : SystemFontCatalog.ForDirectories("/usr/share/fonts/truetype/liberation", "/usr/share/fonts/truetype/dejavu").WithFamilyAliases(SystemFontCatalog.LiberationFamilyAliases),
    };

    private static async Task<byte[]> Edit(byte[] pdf, params PdfContentEdit[] edits)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        var result = PdfContentEditor.Apply(doc, pdf, edits, Options);
        Assert.Empty(result.Warnings);
        return result.Bytes;
    }

    private static async Task<PdfTextPreview> Preview(byte[] pdf, PdfReplaceText edit)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfContentEditor.Preview(doc, edit, Options);
    }

    private static PdfEditableText Starting(PdfEditablePage page, string start) => page.Texts.Single(t => t.Text.StartsWith(start, StringComparison.Ordinal));

    private static string Flat(string text) => text.Replace('\n', ' ');

    /// <summary>The first baseline of a paragraph, read back.</summary>
    private static async Task<(double X, double Y)> FirstBaseline(byte[] pdf, PdfEditableText text)
    {
        var line = (await Preview(pdf, new PdfReplaceText(1, text.Id, text.Text))).Lines[0];
        return (line.BaselineStart.X, line.BaselineStart.Y);
    }

    [Fact]
    public async Task AParagraphBreak_SplitsTheParagraph_TheSecondABlankLineBelow()
    {
        byte[] pdf = Page(Paragraph);
        var before = Starting(await Read(pdf), "The");
        int at = before.Text.IndexOf("and agreed", StringComparison.Ordinal);
        string text = before.Text[..(at - 1)] + Break + before.Text[at..];

        var preview = await Preview(pdf, new PdfReplaceText(1, before.Id, text));
        Assert.Equal(text.Length + 1, preview.Carets.Count);
        Assert.Equal(320, preview.Lines[0].BaselineStart.Y, 2);
        // The second paragraph starts a line and a blank line below the first (no other paragraph shows the document's spacing).
        Assert.Equal(320 - 28, preview.Lines[1].BaselineStart.Y, 2);
        Assert.Equal(40, preview.Lines[1].BaselineStart.X, 2);

        byte[] split = await Edit(pdf, new PdfReplaceText(1, before.Id, text));
        var page = await Read(split);
        var first = Starting(page, "The");
        var second = Starting(page, "and agreed");
        Assert.Equal("The committee reviewed the budget", first.Text);
        Assert.Equal("and agreed to fund the new construction next spring.", Flat(second.Text));
        Assert.Equal((40, 292), (Math.Round((await FirstBaseline(split, second)).X, 1), Math.Round((await FirstBaseline(split, second)).Y, 1)));
        Assert.All(second.Runs, r => Assert.Equal(("Helvetica", 12.0), (r.FontName, r.FontSize)));
        Assert.Equal(PdfTextAlignment.Left, second.Alignment);
        Assert.Contains(page.Texts, t => t.Text == "Quarterly report");
    }

    [Fact]
    public async Task ASplit_KeepsEveryCharactersLook()
    {
        var b = new VectorPdfBuilder();
        int regular = b.Add(Helv), heavy = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        byte[] pdf = AddPage(b, "BT /F1 12 Tf 40 300 Td (Plain words ) Tj /F2 12 Tf (bold words) Tj 1 0 0 rg /F1 14 Tf ( red big) Tj ET",
            $"/Font << /F1 {regular} 0 R /F2 {heavy} 0 R >>");
        var before = Assert.Single((await Read(pdf)).Texts);
        int at = before.Text.IndexOf("bold", StringComparison.Ordinal);
        byte[] split = await Edit(pdf, new PdfReplaceText(1, before.Id, before.Text[..(at - 1)] + Break + before.Text[at..]));

        var page = await Read(split);
        Assert.Equal(2, page.Texts.Count);
        Assert.Equal("Plain words", Starting(page, "Plain").Text);
        var second = Starting(page, "bold");
        Assert.Equal("bold words red big", second.Text);
        Assert.True(second.Runs[0].Bold);
        Assert.Equal(new[] { 1.0, 0, 0 }, second.Runs[^1].Color);
        Assert.Equal(14, second.Runs[^1].FontSize, 2);
        Assert.True((await FirstBaseline(split, second)).Y < 300 - 1.85 * 12 + 0.01);
    }

    [Fact]
    public async Task ANewParagraph_AtTheEnd_TakesTheLook_AndItsStyles()
    {
        byte[] pdf = Page(Paragraph);
        var before = Starting(await Read(pdf), "The");
        string text = before.Text + Break + "Approved in full.";
        int at = text.IndexOf("Approved", StringComparison.Ordinal);
        var edit = new PdfReplaceText(1, before.Id, text)
        {
            Styles = new[] { new PdfStyledRange(at, "Approved".Length, new PdfTextStyle { Bold = true, Color = new[] { 0.0, 0, 1 } }) },
        };
        // While empty, the new paragraph is a line of its own for the caret.
        var empty = await Preview(pdf, new PdfReplaceText(1, before.Id, before.Text + Break));
        Assert.Equal(4, empty.Lines.Count);
        Assert.Equal(3, empty.Carets[^1].Line);
        Assert.Equal(320 - 3 * 14 - 14, empty.Carets[^1].Baseline.Y, 2);

        byte[] added = await Edit(pdf, edit);
        var page = await Read(added);
        Assert.Equal(Flat(before.Text), Flat(Starting(page, "The").Text));
        var fresh = Starting(page, "Approved");
        Assert.Equal("Approved in full.", fresh.Text);
        Assert.True(fresh.Runs[0].Bold);
        Assert.Equal(new[] { 0.0, 0, 1 }, fresh.Runs[0].Color);
        Assert.False(fresh.Runs[^1].Bold);
        Assert.Equal(320 - 3 * 14 - 14, (await FirstBaseline(added, fresh)).Y, 1);
    }

    [Fact]
    public async Task AJoin_TakesTheNextParagraphIntoThisOnesFrame_EvenInTheSameTextObject()
    {
        // Both paragraphs in one text object, a blank line apart.
        byte[] pdf = Page("BT /F1 12 Tf 14 TL 40 320 Td (The committee reviewed the budget) Tj T* (and agreed to fund it.) Tj 0 -28 Td (Work starts next spring.) Tj ET");
        var page = await Read(pdf);
        Assert.Equal(2, page.Texts.Count);
        var first = Starting(page, "The");
        var second = Starting(page, "Work");
        var edit = new PdfReplaceText(1, first.Id, first.Text + " " + second.Text) { Joins = new[] { second.Id } };

        var preview = await Preview(pdf, edit);
        Assert.Equal(edit.NewText, preview.Text);
        Assert.Equal(edit.NewText.Length + 1, preview.Carets.Count);
        Assert.All(preview.Lines, l => Assert.Equal(40, l.BaselineStart.X, 2));
        for (int i = 1; i < preview.Lines.Count; i++) Assert.Equal(14, preview.Lines[i - 1].BaselineStart.Y - preview.Lines[i].BaselineStart.Y, 2);
        Assert.False(preview.Overflows); // it ends above where the joined paragraph ended

        byte[] joined = await Edit(pdf, edit);
        var text = Assert.Single((await Read(joined)).Texts);
        Assert.Equal("The committee reviewed the budget and agreed to fund it. Work starts next spring.", Flat(text.Text));
        Assert.Equal((40, 320), (Math.Round((await FirstBaseline(joined, text)).X, 1), Math.Round((await FirstBaseline(joined, text)).Y, 1)));
    }

    [Fact]
    public async Task AJoinSplitAgain_WithItsSecondParagraphEdited_PutsItBackAParagraphsSpacingBelow()
    {
        byte[] pdf = Page("BT /F1 12 Tf 14 TL 40 320 Td (The committee reviewed the budget) Tj T* (and agreed to fund it.) Tj 0 -28 Td (Work starts next spring.) Tj ET");
        var page = await Read(pdf);
        var first = Starting(page, "The");
        var second = Starting(page, "Work");
        // Joined, then split again where they met, and a word of the second changed.
        var edit = new PdfReplaceText(1, first.Id, first.Text + Break + "Work starts next summer.") { Joins = new[] { second.Id } };
        byte[] result = await Edit(pdf, edit);
        page = await Read(result);
        Assert.Equal(2, page.Texts.Count);
        Assert.Equal(Flat(first.Text), Flat(Starting(page, "The").Text));
        var again = Starting(page, "Work");
        Assert.Equal("Work starts next summer.", again.Text);
        // The document's own spacing between the two: where it was.
        Assert.Equal((40, 278), (Math.Round((await FirstBaseline(result, again)).X, 1), Math.Round((await FirstBaseline(result, again)).Y, 1)));
    }

    [Fact]
    public async Task AJoinedParagraph_KeepsItsCharactersLooks()
    {
        var b = new VectorPdfBuilder();
        int regular = b.Add(Helv), heavy = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        byte[] pdf = AddPage(b, "BT /F1 12 Tf 40 320 Td (Plain first paragraph.) Tj ET BT 1 0 0 rg /F2 12 Tf 40 290 Td (Bold red second.) Tj ET",
            $"/Font << /F1 {regular} 0 R /F2 {heavy} 0 R >>");
        var page = await Read(pdf);
        var first = Starting(page, "Plain");
        var second = Starting(page, "Bold");
        byte[] joined = await Edit(pdf, new PdfReplaceText(1, first.Id, first.Text + " " + second.Text) { Joins = new[] { second.Id } });

        var text = Assert.Single((await Read(joined)).Texts);
        Assert.Equal("Plain first paragraph. Bold red second.", text.Text);
        var bold = text.Runs.Single(r => text.Text.Substring(r.Start, r.Length).StartsWith("Bold", StringComparison.Ordinal));
        Assert.True(bold.Bold);
        Assert.Equal(new[] { 1.0, 0, 0 }, bold.Color);
        Assert.False(text.Runs[0].Bold);
    }

    [Fact]
    public async Task AJoin_OfAParagraphRunningAnotherWay_IsRefused()
    {
        byte[] pdf = Page("BT /F1 12 Tf 40 320 Td (Across the page) Tj ET BT /F1 12 Tf 0 1 -1 0 300 40 Tm (Up the page) Tj ET");
        var page = await Read(pdf);
        var across = Starting(page, "Across");
        var up = Starting(page, "Up");
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        Assert.Throws<ArgumentException>(() => PdfContentEditor.Preview(doc, new PdfReplaceText(1, across.Id, across.Text + up.Text) { Joins = new[] { up.Id } }, Options));
        var result = PdfContentEditor.Apply(doc, pdf, new[] { new PdfReplaceText(1, across.Id, across.Text + up.Text) { Joins = new[] { up.Id } } }, Options);
        Assert.NotEmpty(result.Warnings);
        Assert.Equal(pdf, result.Bytes); // left as it was: no text written twice
    }

    [Fact]
    public async Task ASplitThenAJoin_GivesTheTextBack()
    {
        byte[] pdf = Page(Paragraph);
        var before = Starting(await Read(pdf), "The");
        int at = before.Text.IndexOf("fund", StringComparison.Ordinal);
        byte[] split = await Edit(pdf, new PdfReplaceText(1, before.Id, before.Text[..(at - 1)] + Break + before.Text[at..]));
        var page = await Read(split);
        var first = Starting(page, "The");
        var second = Starting(page, "fund");

        byte[] joined = await Edit(split, new PdfReplaceText(1, first.Id, first.Text + " " + second.Text) { Joins = new[] { second.Id } });
        var after = Starting(await Read(joined), "The");
        Assert.Equal(Flat(before.Text), Flat(after.Text));
        Assert.Equal(3, after.LineBounds.Count);
        Assert.Equal(2, (await Read(joined)).Texts.Count); // and the heading
    }
}
