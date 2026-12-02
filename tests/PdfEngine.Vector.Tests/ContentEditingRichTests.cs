using System;
using System.Collections.Generic;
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
/// Word-like editing in the engine: a paragraph read as runs of one look each, format edits that give
/// a range a new weight, size or colour (re-laid and written like other edits), and a preview of an
/// edit's layout (lines and caret stops) that is the layout the edit writes, and writes nothing.
/// </summary>
public class ContentEditingRichTests
{
    // The installed fonts (Liberation, which stands in for Arial, where the tests run off Windows).
    private static readonly PdfContentEditOptions Options = new()
    {
        Fonts = OperatingSystem.IsWindows() ? SystemFontCatalog.Installed
            : SystemFontCatalog.ForDirectories("/usr/share/fonts/truetype/liberation", "/usr/share/fonts/truetype/dejavu").WithFamilyAliases(SystemFontCatalog.LiberationFamilyAliases),
    };

    private static async Task<PdfContentEditResult> Edit(byte[] pdf, params PdfContentEdit[] edits)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfContentEditor.Apply(doc, pdf, edits, Options);
    }

    private static async Task<PdfTextPreview> Preview(byte[] pdf, int textId, string text, params PdfStyledRange[] styles)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfContentEditor.Preview(doc, 1, textId, text, styles, Options);
    }

    private static async Task<PdfEditableText> Body(byte[] pdf) => (await Read(pdf)).Texts.Single(t => t.Text.StartsWith("The", StringComparison.Ordinal));

    private static string Of(PdfEditableText text, PdfTextRun run) => text.Text.Substring(run.Start, run.Length);

    /// <summary>The run a word is in, which must be all of it but for a space after it.</summary>
    private static PdfTextRun RunOf(PdfEditableText text, string word)
    {
        int at = text.Text.IndexOf(word, StringComparison.Ordinal);
        var run = text.Runs.Single(r => r.Start <= at && at < r.Start + r.Length);
        Assert.Equal(word, Of(text, run).TrimEnd());
        return run;
    }

    // A line's text, without the spaces it wraps after.
    private static string LineText(PdfTextPreview preview, PdfPreviewLine line) => preview.Text.Substring(line.Start, line.Length).TrimEnd();

    /// <summary>One line in three looks: Helvetica, Helvetica-Bold, and Helvetica again, bigger and red.</summary>
    private static byte[] Mixed()
    {
        var b = new VectorPdfBuilder();
        int regular = b.Add(Helv), heavy = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        return AddPage(b, "BT /F1 12 Tf 40 300 Td (Plain words ) Tj /F2 12 Tf (bold words) Tj 1 0 0 rg /F1 14 Tf ( red big) Tj ET",
            $"/Font << /F1 {regular} 0 R /F2 {heavy} 0 R >>");
    }

    [Fact]
    public async Task Runs_AreReadFromAParagraphOfMixedFontsSizesAndColours()
    {
        var text = Assert.Single((await Read(Mixed())).Texts);
        Assert.Equal("Plain words bold words red big", text.Text);
        Assert.Equal(new[] { "Plain words ", "bold words ", "red big" }, text.Runs.Select(r => Of(text, r)));
        var (plain, bold, red) = (text.Runs[0], text.Runs[1], text.Runs[2]);
        Assert.Equal(("Helvetica", 12.0, false, false), (plain.FontName, plain.FontSize, plain.Bold, plain.Italic));
        Assert.Equal(new[] { 0.0, 0, 0 }, plain.Color);
        Assert.Equal(("Helvetica-Bold", 12.0, true), (bold.FontName, bold.FontSize, bold.Bold));
        Assert.Equal(("Helvetica", 14.0, false), (red.FontName, red.FontSize, red.Bold));
        Assert.Equal(new[] { 1.0, 0, 0 }, red.Color);
        // The paragraph's own look is still its first character's.
        Assert.Equal(("Helvetica", false), (text.FontName, text.Bold));
    }

    [Fact]
    public async Task Runs_OfAPlainParagraph_AreOne()
    {
        var text = await Body(Page(Paragraph));
        var run = Assert.Single(text.Runs);
        Assert.Equal((0, text.Text.Length, 12.0), (run.Start, run.Length, run.FontSize));
    }

    [Fact]
    public async Task FormattingAWordBold_WritesItInTheInstalledBoldFace_AndKeepsTheRest()
    {
        byte[] pdf = Page(Paragraph);
        var before = await Body(pdf);
        int at = before.Text.IndexOf("committee", StringComparison.Ordinal);
        var result = await Edit(pdf, new PdfFormatText(1, before.Id, at, "committee".Length, new PdfTextStyle { Bold = true }));
        Assert.NotEmpty(result.EmbeddedFonts);

        var after = await Body(result.Bytes);
        Assert.Equal(before.Text, after.Text);
        var bold = RunOf(after, "committee");
        Assert.True(bold.Bold);
        Assert.Equal(12, bold.FontSize, 2);
        Assert.Equal(new[] { 0.0, 0, 0 }, bold.Color);
        // Everything else is still plain Helvetica.
        Assert.All(after.Runs.Where(r => r != bold), r => Assert.Equal(("Helvetica", false, 12.0), (r.FontName, r.Bold, r.FontSize)));
        Assert.Equal(3, after.LineBounds.Count);
    }

    [Fact]
    public async Task FormattingAWordBiggerAndRed_ReflowsTheParagraph()
    {
        byte[] pdf = Page(Paragraph);
        var before = await Body(pdf);
        int at = before.Text.IndexOf("budget", StringComparison.Ordinal);
        var style = new PdfTextStyle { Size = 14.5, Color = new[] { 1.0, 0, 0 } };
        // The first line is the widest: the bigger word no longer fits on it.
        var preview = await Preview(pdf, before.Id, before.Text, new PdfStyledRange(at, "budget".Length, style));
        Assert.Equal("The committee reviewed the", LineText(preview, preview.Lines[0]));

        var result = await Edit(pdf, new PdfFormatText(1, before.Id, at, "budget".Length, style));
        Assert.Empty(result.EmbeddedFonts); // Helvetica has the letters: only the size and colour change
        var after = await Body(result.Bytes);
        Assert.Equal(before.Text, after.Text);
        var big = RunOf(after, "budget");
        Assert.Equal(14.5, big.FontSize, 2);
        Assert.Equal(new[] { 1.0, 0, 0 }, big.Color);
        Assert.False(big.Bold);
        Assert.All(after.Runs.Where(r => r != big), r => Assert.Equal((12.0, 0.0), (r.FontSize, r.Color[0])));

        // Written as previewed.
        var again = await Preview(result.Bytes, after.Id, after.Text);
        Assert.Equal(preview.Lines.Select(l => LineText(preview, l)), again.Lines.Select(l => LineText(again, l)));
    }

    [Fact]
    public async Task FormattingALine_AndAWholeParagraph()
    {
        byte[] pdf = Page(Paragraph);
        var before = await Body(pdf);
        int lineEnd = before.Text.IndexOf("budget", StringComparison.Ordinal) + "budget".Length;

        // The first line in a serif family: written in it, the rest as it was.
        var serif = await Edit(pdf, new PdfFormatText(1, before.Id, 0, lineEnd, new PdfTextStyle { FontFamily = "Times New Roman" }));
        var after = await Body(serif.Bytes);
        Assert.Equal(before.Text, after.Text);
        Assert.Equal(new[] { before.Text[..(lineEnd + 1)], before.Text[(lineEnd + 1)..] }, after.Runs.Select(r => Of(after, r)));
        Assert.Matches("Times|Serif", after.Runs[0].FontName);
        Assert.Equal(("Helvetica", 12.0), (after.Runs[1].FontName, after.Runs[1].FontSize));

        // The whole paragraph bold and italic: one run again.
        var all = await Edit(pdf, new PdfFormatText(1, before.Id, 0, before.Text.Length, new PdfTextStyle { Bold = true, Italic = true }));
        after = await Body(all.Bytes);
        Assert.Equal(before.Text, after.Text);
        var run = Assert.Single(after.Runs);
        Assert.True(run.Bold && run.Italic, $"{run.FontName} is bold and italic");
    }

    [Fact]
    public async Task FormattingBoldTextNotBold_WritesItInTheRegularFace()
    {
        byte[] pdf = Mixed();
        var before = Assert.Single((await Read(pdf)).Texts);
        var result = await Edit(pdf, new PdfFormatText(1, before.Id, before.Runs[1].Start, "bold words".Length, new PdfTextStyle { Bold = false }));
        var after = Assert.Single((await Read(result.Bytes)).Texts);
        Assert.Equal(before.Text, after.Text);
        Assert.All(after.Runs, r => Assert.False(r.Bold, $"{r.FontName} is not bold"));
        Assert.Equal(new[] { 1.0, 0, 0 }, RunOf(after, "red big").Color);
    }

    [Fact]
    public async Task ReplacingText_WithStyles_GivesTheNewWordsTheirLook()
    {
        byte[] pdf = Page(Paragraph);
        var before = await Body(pdf);
        string text = before.Text.Replace("fund", "finance", StringComparison.Ordinal);
        int at = text.IndexOf("finance", StringComparison.Ordinal);
        var result = await Edit(pdf, new PdfReplaceText(1, before.Id, text)
        {
            Styles = new[] { new PdfStyledRange(at, "finance".Length, new PdfTextStyle { Italic = true, Color = new[] { 0.0, 0, 1 } }) },
        });
        var after = await Body(result.Bytes);
        Assert.Equal(text, after.Text);
        var italic = RunOf(after, "finance");
        Assert.True(italic.Italic);
        Assert.False(italic.Bold);
        Assert.Equal(new[] { 0.0, 0, 1 }, italic.Color);
        Assert.All(after.Runs.Where(r => r != italic), r => Assert.False(r.Italic));
    }

    [Fact]
    public async Task Preview_HasACaretStopForEveryPosition_InOrderAlongEachLine()
    {
        byte[] pdf = Page(Paragraph);
        var para = await Body(pdf);
        string text = para.Text.Replace("the budget", "the budget for the coming year in great detail", StringComparison.Ordinal);
        var preview = await Preview(pdf, para.Id, text);

        Assert.Equal(text, preview.Text);
        Assert.Equal(text.Length + 1, preview.Carets.Count);
        Assert.Equal(Enumerable.Range(0, text.Length + 1), preview.Carets.Select(c => c.Index));
        Assert.True(preview.Lines.Count > 3, "the paragraph grew by a line");
        Assert.True(preview.Overflows);
        // Every line starts at the paragraph's left edge, 14 pt below the one before.
        Assert.All(preview.Lines, l => Assert.Equal(40, l.BaselineStart.X, 2));
        for (int i = 1; i < preview.Lines.Count; i++) Assert.Equal(14, preview.Lines[i - 1].BaselineStart.Y - preview.Lines[i].BaselineStart.Y, 3);
        Assert.Equal(320, preview.Lines[0].BaselineStart.Y, 3);

        for (int i = 0; i < preview.Lines.Count; i++)
        {
            var line = preview.Lines[i];
            var stops = preview.Carets.Where(c => c.Line == i).ToList();
            // Its characters' stops, on its baseline, in order from its start; where it wraps is the next line's start.
            var expected = Enumerable.Range(line.Start, line.Length).ToList();
            if (i == preview.Lines.Count - 1 || preview.Lines[i + 1].Start != line.Start + line.Length) expected.Add(line.Start + line.Length);
            Assert.Equal(expected, stops.Select(c => c.Index));
            Assert.Equal(line.BaselineStart.X, stops[0].Baseline.X, 3);
            for (int k = 1; k < stops.Count; k++) Assert.True(stops[k].Baseline.X >= stops[k - 1].Baseline.X - 1e-6, $"stop {stops[k].Index} is before stop {stops[k - 1].Index}");
            Assert.All(stops, c => Assert.Equal(line.BaselineStart.Y, c.Baseline.Y, 3));
            Assert.All(stops, c => Assert.True(c.Top.Y > c.Baseline.Y && c.Bottom.Y < c.Baseline.Y && c.Top.Y - c.Bottom.Y > 10));
        }
        // A word's stops are its letters' advances apart: "The" in 12 pt Helvetica.
        Assert.Equal(40 + (611 + 556 + 556) / 1000.0 * 12, preview.Carets[3].Baseline.X, 2);
        Assert.Equal(preview.Lines.Count - 1, preview.Carets[^1].Line);
    }

    [Fact]
    public async Task Preview_OfARightToLeftWord_StepsBackwardsAlongIt()
    {
        byte[] pdf = Page(Paragraph);
        var para = await Body(pdf);
        const string word = "שלום";
        string text = para.Text.Replace("fund", word, StringComparison.Ordinal);
        var preview = await Preview(pdf, para.Id, text);
        Assert.Equal(text.Length + 1, preview.Carets.Count);
        var stops = preview.Carets.Skip(text.IndexOf(word, StringComparison.Ordinal)).Take(word.Length).ToList();
        Assert.All(stops, c => Assert.Equal(stops[0].Line, c.Line));
        for (int k = 1; k < stops.Count; k++) Assert.True(stops[k].Baseline.X < stops[k - 1].Baseline.X, "each letter is left of the one before");
    }

    [Fact]
    public async Task Preview_IsWhatApplyWrites_AndChangesNothing()
    {
        byte[] pdf = Page(Paragraph + "BT /F1 12 Tf 40 200 Td (Footer) Tj ET");
        byte[] copy = pdf.ToArray();
        var para = await Body(pdf);
        string text = para.Text.Replace("agreed", "unanimously agreed", StringComparison.Ordinal);

        PdfTextPreview preview;
        byte[] applied;
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
        {
            preview = PdfContentEditor.Preview(doc, 1, para.Id, text, options: Options);
            Assert.Equal(para.Text, PdfContentEditor.Read(doc, 1).Texts.Single(t => t.Id == para.Id).Text);
            // The same document edits as it would have without the preview: nothing it made is left behind.
            applied = PdfContentEditor.Apply(doc, pdf, new[] { new PdfReplaceText(1, para.Id, text) }, Options).Bytes;
        }
        Assert.Equal(copy, pdf);
        Assert.Equal((await Edit(pdf, new PdfReplaceText(1, para.Id, text))).Bytes, applied);

        var after = await Body(applied);
        Assert.Equal(text, after.Text);
        Assert.Equal(after.LineBounds.Count, preview.Lines.Count);
        var again = await Preview(applied, after.Id, after.Text);
        Assert.Equal(preview.Lines.Select(l => (l.Start, l.Length)), again.Lines.Select(l => (l.Start, l.Length)));
        foreach (var (a, b) in preview.Lines.Zip(again.Lines))
        {
            Assert.Equal(a.BaselineStart.X, b.BaselineStart.X, 2);
            Assert.Equal(a.BaselineStart.Y, b.BaselineStart.Y, 2);
            Assert.Equal(a.BaselineEnd.X, b.BaselineEnd.X, 2);
        }
        foreach (var (a, b) in preview.Carets.Zip(again.Carets))
        {
            Assert.Equal(a.Line, b.Line);
            Assert.Equal(a.Baseline.X, b.Baseline.X, 2);
        }
    }

    [Fact]
    public async Task Preview_OfTheTextAsItIs_HasTheParagraphsOwnLines()
    {
        byte[] pdf = Page("BT /F1 12 Tf 14 TL 40 320 Td (Jane Doe, Director of Operations) Tj T* (12 High St) Tj T* (Springfield) Tj ET");
        var text = Assert.Single((await Read(pdf)).Texts);
        var preview = await Preview(pdf, text.Id, text.Text);
        Assert.Equal(new[] { "Jane Doe, Director of Operations", "12 High St", "Springfield" }, preview.Lines.Select(l => LineText(preview, l)));
        Assert.Equal(text.Text.Length + 1, preview.Carets.Count);
        // Before a line break: the end of its line; after it: the start of the next.
        int br = text.Text.IndexOf('\n');
        Assert.Equal((0, 1), (preview.Carets[br].Line, preview.Carets[br + 1].Line));
        Assert.Equal(40, preview.Carets[br + 1].Baseline.X, 2);
        Assert.True(preview.Carets[br].Baseline.X > 150);
        Assert.False(preview.Overflows);
        Assert.Empty(preview.Warnings);
    }

    [Theory]
    [InlineData(PdfTextAlignment.Center)]
    [InlineData(PdfTextAlignment.Right)]
    public async Task ANewAlignment_LaysEveryLineOutInIt_AsPreviewed(PdfTextAlignment alignment)
    {
        byte[] pdf = Page(Paragraph);
        var before = await Body(pdf);
        Assert.Equal(PdfTextAlignment.Left, before.Alignment);
        var edit = new PdfReplaceText(1, before.Id, before.Text) { Alignment = alignment };

        PdfTextPreview preview;
        using (var doc = await PdfVectorDocument.OpenAsync(pdf)) preview = PdfContentEditor.Preview(doc, edit, Options);
        // The widest line spans the paragraph; the others sit at its centre or its right edge.
        double left = preview.Lines.Min(l => l.BaselineStart.X), right = preview.Lines.Max(l => l.BaselineEnd.X);
        Assert.Equal(40, left, 1);
        foreach (var line in preview.Lines)
        {
            if (alignment == PdfTextAlignment.Center) Assert.Equal((left + right) / 2, (line.BaselineStart.X + line.BaselineEnd.X) / 2, 1);
            else Assert.Equal(right, line.BaselineEnd.X, 1);
        }
        Assert.True(preview.Lines[2].BaselineStart.X > 45, "the shortest line moved");

        // The same text with no alignment given is laid out as it is.
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
            Assert.All(PdfContentEditor.Preview(doc, edit with { Alignment = null }, Options).Lines, l => Assert.Equal(40, l.BaselineStart.X, 2));

        var result = await Edit(pdf, edit);
        var after = await Body(result.Bytes);
        Assert.Equal(before.Text, after.Text);
        Assert.Equal(alignment, after.Alignment);
        Assert.Equal(preview.Lines.Count, after.LineBounds.Count);
        var again = await Preview(result.Bytes, after.Id, after.Text);
        foreach (var (a, b) in preview.Lines.Zip(again.Lines)) Assert.Equal(a.BaselineStart.X, b.BaselineStart.X, 1);
    }
}
