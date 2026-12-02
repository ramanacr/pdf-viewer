using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Tests.Fixtures;
using PdfViewer.Editing;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Annotations;
using Xunit;

namespace PdfEngine.Vector.Skia.Tests;

/// <summary>
/// Editing page text in the browser viewer's engine layer: paragraphs read from the document, a
/// <see cref="ViewerTextEdit"/> laid out by the engine in points of the page as shown (rotated pages
/// too), the live drawing of the edited area, splits and joins, the overlap of the paragraph below,
/// and the edit written as one text edit with its own undo, the reader's annotations kept over it.
/// The fonts for new characters are the web viewer's bundled Liberation fonts.
/// </summary>
public class WebTextEditTests
{
    private const char Break = ParagraphEditor.Separator;

    /// <summary>The bundled fonts of the web viewer (src/PdfViewer.Web/wwwroot/fonts), as the viewer gives them to the engine.</summary>
    private static SystemFontCatalog BundledFonts() =>
        SystemFontCatalog.ForDirectory(FontDirectory()).WithFamilyAliases(SystemFontCatalog.LiberationFamilyAliases);

    private static string FontDirectory([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        // This file is tests/PdfEngine.Vector.Skia.Tests/: the repository is two folders up.
        string fonts = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "PdfViewer.Web", "wwwroot", "fonts"));
        Assert.True(Directory.Exists(fonts), fonts);
        return fonts;
    }

    /// <summary>A three-line paragraph at 12 pt (14 pt leading) on a 400 pt page, and one below it (or turned by /Rotate).</summary>
    private static byte[] Page(int rotate = 0, double? below = 28)
    {
        var b = new VectorPdfBuilder();
        int font = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        string second = below is { } d ? $"BT /F1 12 Tf 40 {292 - d} Td (Work starts next spring.) Tj ET" : string.Empty;
        b.AddPage("BT /F1 12 Tf 14 TL 40 320 Td (The committee reviewed the budget) Tj T* (and agreed to fund the new) Tj T* (construction of the hall.) Tj ET " + second,
            $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 400 400]", extra: rotate != 0 ? $"/Rotate {rotate}" : string.Empty);
        return b.Build();
    }

    private static async Task<ViewerDocument> Open(byte[] pdf)
    {
        // The pages drawn with the bundled fonts fetched as needed, as in the browser.
        string folder = FontDirectory();
        var fonts = OnDemandFontSource.Liberation((file, _) => Task.FromResult<byte[]?>(File.ReadAllBytes(Path.Combine(folder, file))));
        var doc = await ViewerDocument.OpenAsync(pdf, options: new ViewerOptions { Fonts = fonts });
        doc.EditFonts = BundledFonts();
        return doc;
    }

    private static async Task<ViewerTextEdit> Begin(ViewerDocument doc, string start)
    {
        var page = await doc.ReadParagraphsAsync(1);
        var edit = new ViewerTextEdit(doc, page, page.Texts.Single(t => t.Text.StartsWith(start, StringComparison.Ordinal)).Id);
        await edit.WhenLaidOutAsync();
        Assert.True(edit.Editor.HasLayout, edit.Problem);
        return edit;
    }

    /// <summary>The annotations of the current revision (the document reads those of the file as opened).</summary>
    private static async Task<IReadOnlyList<ViewerAnnotation>> Annotations(ViewerDocument doc)
    {
        await using var current = await ViewerDocument.OpenAsync(doc.Bytes);
        return await current.ReadAnnotationsAsync();
    }

    private static async Task<IReadOnlyList<string>> Texts(ViewerDocument doc) =>
        (await doc.ReadParagraphsAsync(1)).Texts.Select(t => t.Text.Replace('\n', ' ')).ToList();

    [Fact]
    public async Task AnEdit_IsWrittenAsOneTextEdit_WithItsOwnUndo()
    {
        await using var doc = await Open(Page(below: null));
        Assert.True(doc.CanEditText);
        Assert.Null(doc.TextEditRestriction);
        var edit = await Begin(doc, "The");
        // At the start the caret stands on the paragraph's left edge (40 pt), across its first line: 80 pt from the top.
        var (x1, y1, x2, y2) = edit.Caret!.Value;
        Assert.Equal(40, x1, 2);
        Assert.Equal(x1, x2, 6);
        Assert.InRange(y1, 80, 84);
        Assert.True(y2 < y1);

        edit.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        edit.Editor.Type(" Approved.");
        await edit.WhenLaidOutAsync();
        Assert.Contains(edit.Glyphs, g => g.Text == "A" && Math.Abs(g.Angle) < 0.01);

        int revision = doc.TextRevision;
        var result = await edit.CommitAsync();
        Assert.True(result!.Value.Written);
        Assert.True(doc.IsEdited);
        Assert.Equal(revision + 1, doc.TextRevision);
        Assert.Equal("The committee reviewed the budget and agreed to fund the new construction of the hall. Approved.", Assert.Single(await Texts(doc)));
        // The edit is an incremental update of the file as opened.
        Assert.True(doc.Bytes.AsSpan(0, doc.OriginalBytes.Length).SequenceEqual(doc.OriginalBytes));

        Assert.True(doc.CanUndoTextEdit);
        Assert.True(await doc.UndoTextEditAsync());
        Assert.Equal(doc.OriginalBytes, doc.Bytes);
        Assert.False(doc.CanUndoTextEdit);
        Assert.True(await doc.RedoTextEditAsync());
        Assert.EndsWith("Approved.", Assert.Single(await Texts(doc)), StringComparison.Ordinal);

        // A paragraph read before is of an earlier revision: its edit is refused, not written over another paragraph.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            edit.Editor.Type("!");
            await edit.CommitAsync();
        });
    }

    [Fact]
    public async Task NothingChanged_WritesNothing_AndAnEmptyNewParagraphIsNoChange()
    {
        await using var doc = await Open(Page(below: null));
        var edit = await Begin(doc, "The");
        edit.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        edit.Editor.HandleKey(EditorKey.Enter);
        await edit.WhenLaidOutAsync();
        // The caret has the new paragraph's line, a blank line below the paragraph.
        Assert.InRange(edit.Caret!.Value.Y1, 400 - 264 - 3, 400 - 264 + 3);
        Assert.Null(await edit.CommitAsync());
        Assert.False(doc.IsEdited);
        Assert.False(doc.CanUndoTextEdit);
    }

    [Fact]
    public async Task OnARotatedPage_TheCaretAndClicksAreOnThePageAsShown()
    {
        await using var doc = await Open(Page(rotate: 90, below: null));
        var edit = await Begin(doc, "The");
        // Turned a quarter clockwise: the lines run down the shown page, so the caret lies across it.
        var (x1, y1, x2, y2) = edit.Caret!.Value;
        Assert.Equal(y1, y2, 6);
        Assert.True(Math.Abs(x2 - x1) > 10);
        // User (40, 320) is shown at (400 - 80, 40) = (320, 40); the text runs down from there, its tops to the right.
        Assert.Equal(40, y1, 2);
        Assert.Contains(edit.Glyphs, g => Math.Abs(g.Angle - 90) < 0.01);
        int index = edit.HitTest(320 + 4, 40 + 30);
        Assert.Equal(0, edit.Editor.Layout!.Carets[index].Line);
        Assert.InRange(index, 3, 8);
    }

    [Fact]
    public async Task TheLiveDrawing_IsTheEditedAreaWithTheEditMade()
    {
        await using var doc = await Open(Page(below: null));
        var edit = await Begin(doc, "The");
        Assert.Null(await edit.RenderLiveAsync(2, false)); // nothing to draw before a change
        edit.Editor.Type("Plainly, ");
        await edit.WhenLaidOutAsync();
        var live = await edit.RenderLiveAsync(2, false);
        Assert.NotNull(live);
        var (bitmap, area, version) = live!.Value;
        Assert.Equal(edit.Editor.Version, version);
        Assert.Equal((int)Math.Round(area.Width * 2), bitmap.Width);
        Assert.True(area.X <= 40 && area.Y <= 400 - 330 && area.X + area.Width >= 230);
        Assert.False(doc.IsEdited); // nothing written
        // Some of its pixels are ink.
        var px = bitmap.Pixels;
        bool ink = false;
        for (int i = 0; i + 3 < px.Count && !ink; i += 4) ink = px[i] < 128;
        Assert.True(ink);
    }

    [Fact]
    public async Task ALayoutThatGrowsTheEditedArea_IsReported_SoTheLiveDrawingIsMadeAgain()
    {
        // The viewer draws the area again on every Changed: the area a layout brings must come with one,
        // or a drawing made before that layout (the area one line short) would stay.
        await using var doc = await Open(Page(below: null));
        var edit = await Begin(doc, "The");
        var start = edit.EditBounds;
        var reported = new List<ViewerRect>();
        edit.Changed += () => reported.Add(edit.EditBounds);
        edit.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        edit.Editor.Type(" The hall will seat four hundred people, open in the autumn of next year, and be let for concerts, lectures and meetings.");
        await edit.WhenLaidOutAsync();
        Assert.True(edit.EditBounds.Height > start.Height + 5);
        Assert.Equal(edit.EditBounds, reported[^1]);
        var live = await edit.RenderLiveAsync(2, false);
        var area = live!.Value.Area;
        Assert.True(area.Y <= edit.EditBounds.Y && area.Y + area.Height >= edit.EditBounds.Y + edit.EditBounds.Height);
    }

    [Fact]
    public async Task SplitsAndJoins_AreOneEdit_AndAGrowingParagraphReportsTheOneBelow()
    {
        await using var doc = await Open(Page(below: 28));
        var edit = await Begin(doc, "Work");
        Assert.True(edit.Editor.HandleKey(EditorKey.Backspace)); // joins the paragraph above
        Assert.Equal(2, edit.Covered.Count);
        edit.Editor.Type(" ");
        Assert.True((await edit.CommitAsync())!.Value.Written);
        Assert.Equal("The committee reviewed the budget and agreed to fund the new construction of the hall. Work starts next spring.", Assert.Single(await Texts(doc)));

        // Split again, after "hall.", into two paragraphs.
        edit = await Begin(doc, "The");
        int at = edit.Editor.Text.IndexOf("Work", StringComparison.Ordinal);
        edit.Editor.MoveTo(at - 1);
        edit.Editor.Delete();
        edit.Editor.HandleKey(EditorKey.Enter);
        Assert.Contains(Break, edit.Editor.Text);
        Assert.True((await edit.CommitAsync())!.Value.Written);
        Assert.Equal(2, (await Texts(doc)).Count);
        Assert.True(await doc.UndoTextEditAsync());
        Assert.Single(await Texts(doc));

        // Grown over the paragraph below: reported, on the page as shown.
        await using var two = await Open(Page(below: 24));
        edit = await Begin(two, "The");
        Assert.Empty(edit.Overlapped);
        edit.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        edit.Editor.Type(" The hall will seat four hundred people, open in the autumn of next year, and be let for concerts, lectures and meetings.");
        await edit.WhenLaidOutAsync();
        Assert.True(edit.Overflows);
        var below = Assert.Single(edit.Overlapped);
        Assert.InRange(below.Y, 400 - 278, 400 - 266);
    }

    [Fact]
    public async Task TheReadersAnnotations_StayOverTextEdits_AndTheirUndo()
    {
        await using var doc = await Open(Page(below: null));
        var session = await ViewerEditSession.StartAsync(doc);
        session.AddNote(1, new ViewerPoint(300, 50), "Check the figures");
        Assert.True((await session.ApplyAsync()).Written);
        Assert.Single(await Annotations(doc));

        var edit = await Begin(doc, "The");
        edit.Editor.Type("Note: ");
        Assert.True((await edit.CommitAsync())!.Value.Written);
        Assert.Single(await Annotations(doc));
        Assert.StartsWith("Note: The", Assert.Single(await Texts(doc)), StringComparison.Ordinal);

        Assert.True(await doc.UndoTextEditAsync());
        Assert.Single(await Annotations(doc));
        Assert.StartsWith("The", Assert.Single(await Texts(doc)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheParagraphAtAPoint_IsFoundAgainAfterAWrite()
    {
        await using var doc = await Open(Page(below: 28));
        var page = await doc.ReadParagraphsAsync(1);
        var geometry = doc.Geometry[0];
        // "Work starts…" at user y 264: 136 pt from the top as shown.
        Assert.StartsWith("Work", ViewerTextEdit.ParagraphAt(page, geometry, 60, 400 - 266)!.Text, StringComparison.Ordinal);
        Assert.StartsWith("The", ViewerTextEdit.ParagraphAt(page, geometry, 60, 400 - 318)!.Text, StringComparison.Ordinal);
        Assert.Null(ViewerTextEdit.ParagraphAt(page, geometry, 380, 380));

        // Paragraph A written; B, clicked before, is found by where it is in the new revision.
        var edit = await Begin(doc, "The");
        edit.Editor.Type("So: ");
        Assert.True((await edit.CommitAsync())!.Value.Written);
        var again = ViewerTextEdit.ParagraphAt(await doc.ReadParagraphsAsync(1), geometry, 60, 400 - 266);
        Assert.Equal("Work starts next spring.", again!.Text);
    }

    [Fact]
    public async Task TheUndoHistory_KeepsTheLastSteps()
    {
        await using var doc = await Open(Page(below: null));
        for (int i = 0; i < ViewerDocument.MaxTextUndoSteps + 3; i++)
        {
            var edit = await Begin(doc, i == 0 ? "The" : "x");
            edit.Editor.MoveTo(0);
            edit.Editor.Type("x");
            Assert.True((await edit.CommitAsync())!.Value.Written);
        }
        int undone = 0;
        while (await doc.UndoTextEditAsync()) undone++;
        Assert.Equal(ViewerDocument.MaxTextUndoSteps, undone);
        // The oldest steps were dropped: the text keeps the first three edits.
        Assert.StartsWith("xxxThe", Assert.Single(await Texts(doc)), StringComparison.Ordinal);
    }
    /// <summary>A UI thread's context that keeps what is posted until the test runs it (as a message loop would).</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly List<(SendOrPostCallback Callback, object? State)> _posted = new();

        public int Pending
        {
            get { lock (_posted) return _posted.Count; }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_posted) _posted.Add((d, state));
        }

        public void Run()
        {
            List<(SendOrPostCallback Callback, object? State)> now;
            lock (_posted)
            {
                now = _posted.ToList();
                _posted.Clear();
            }
            foreach (var (callback, state) in now) callback(state);
        }
    }

    [Fact]
    public async Task WithAUiContext_LayoutsAreMadeOnWorkers_AndAppliedOnlyThroughTheContext()
    {
        await using var doc = await Open(Page(below: null));
        var page = await doc.ReadParagraphsAsync(1);
        var ui = new QueuedContext();
        using var edit = new ViewerTextEdit(doc, page, page.Texts.Single().Id, uiContext: ui);
        int changes = 0;
        edit.Changed += () => changes++;
        await edit.WhenLaidOutAsync();
        // Laid out, but nothing applied until the UI thread runs what was posted.
        Assert.False(edit.Editor.HasLayout);
        Assert.Equal(0, changes);
        Assert.Equal(1, ui.Pending);
        ui.Run();
        Assert.True(edit.Editor.HasLayout, edit.Problem);
        Assert.True(changes > 0);
        Assert.NotNull(edit.CaretAt(edit.Editor.Text.Length));
        Assert.Equal(edit.Caret, edit.CaretAt(edit.Editor.Caret));

        // A layout of an older text is not applied over a newer one.
        edit.Editor.MoveTo(edit.Editor.Text.Length);
        edit.Editor.Type(" Done.");
        await edit.WhenLaidOutAsync();
        edit.Editor.Type("!");
        await edit.WhenLaidOutAsync();
        ui.Run();
        Assert.True(edit.Editor.HasLayout);
        Assert.EndsWith("Done.!", edit.Editor.Layout!.Text, StringComparison.Ordinal);

        // The live drawing also runs on a worker.
        var live = await edit.RenderLiveAsync(1, false);
        Assert.NotNull(live);
        Assert.Equal(edit.Editor.Version, live!.Value.Version);
    }
}
