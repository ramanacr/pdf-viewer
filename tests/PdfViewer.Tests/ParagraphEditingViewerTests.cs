using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Tests.Fixtures;
using PdfViewer.Editing;
using PdfViewer.ViewModels;
using Xunit;

namespace PdfViewer.Tests;

/// <summary>
/// Editing a paragraph on the page in the viewer: the session lays the paragraph out with the engine
/// after every change and places the caret and the selection on the page; typing, formatting and
/// alignment are written as one revision (one undo step) when the edit ends, and nothing at all when
/// it is cancelled or changes nothing.
/// </summary>
public class ParagraphEditingViewerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ParagraphEditing_" + Guid.NewGuid().ToString("N"));
    public ParagraphEditingViewerTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeClipboard : ITextClipboard
    {
        public string? Text { get; set; }
        public string? GetText() => Text;
        public void SetText(string text) => Text = text;
    }

    /// <summary>A three-line left-aligned paragraph at 12 pt with 14 pt leading (as written, or turned a quarter left), on a 400 pt page.</summary>
    private string Document(bool turned = false, bool heading = false)
    {
        var b = new VectorPdfBuilder();
        int font = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        string place = turned ? "0 1 -1 0 300 40 Tm" : "40 320 Td";
        string above = heading ? "BT /F1 18 Tf 40 360 Td (Quarterly report) Tj ET\n" : string.Empty;
        b.AddPage($"{above}BT /F1 12 Tf 14 TL {place} (The committee reviewed the budget) Tj T* (and agreed to fund the new) Tj T* (construction next spring.) Tj ET",
            $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 400 400]");
        string path = Path.Combine(_dir, turned ? "turned.pdf" : heading ? "two.pdf" : "doc.pdf");
        File.WriteAllBytes(path, b.Build());
        return path;
    }

    private static async Task<MainViewModel> Open(string path)
    {
        var vm = new MainViewModel { ShowMessageBoxAction = (_, _, _, _) => { }, TextClipboard = new FakeClipboard() };
        await vm.LoadDocumentAsync(path);
        vm.IsEditingContent = true;
        await vm.EnsureEditItemsAsync(vm.Pages[0]);
        return vm;
    }

    private static ContentEditItem Paragraph(MainViewModel vm) => vm.Pages[0].EditItems.Single(i => i.Kind == ContentEditKind.Text);

    private static ContentEditItem Paragraph(MainViewModel vm, string start) =>
        vm.Pages[0].EditItems.Single(i => i.Kind == ContentEditKind.Text && i.Text.StartsWith(start, StringComparison.Ordinal));

    private static async Task<ParagraphEditSession> Begin(MainViewModel vm, ContentEditItem? item = null)
    {
        var session = vm.BeginTextEdit(item ?? Paragraph(vm));
        Assert.NotNull(session);
        Assert.Same(session, vm.ActiveTextEdit);
        await session!.WhenLaidOutAsync();
        Assert.True(session.Editor.HasLayout, session.Problem);
        return session;
    }

    private static async Task<PdfEditableText> ReadBack(MainViewModel vm) => (await ReadAll(vm)).Single();

    private static async Task<System.Collections.Generic.IReadOnlyList<PdfEditableText>> ReadAll(MainViewModel vm)
    {
        using var doc = await PdfVectorDocument.OpenAsync(vm.CurrentDocumentBytes()!);
        return PdfContentEditor.Read(doc, 1).Texts;
    }

    [Fact]
    public async Task TheCaretAndSelection_AreDrawnWhereTheEngineLaysTheParagraphOut()
    {
        using var vm = await Open(Document());
        var item = Paragraph(vm);
        var s = await Begin(vm);
        Assert.Equal(3, s.LineBounds.Count);
        Assert.False(s.Overflows);

        // At the start: the caret stands on the paragraph's left edge, as tall as its first line.
        var (bottom, top) = s.Caret!.Value;
        Assert.Equal(40 / 400.0, bottom.X, 3);
        Assert.Equal(bottom.X, top.X, 6);
        Assert.InRange(top.Y, item.Bounds.Top - 0.01, item.Bounds.Top + 0.01);
        Assert.True(bottom.Y - top.Y > 10 / 400.0);

        // Down goes to the next line; End to its end; a click on the third line puts the caret there.
        Assert.True(s.Editor.HandleKey(EditorKey.Down));
        Assert.Equal(1, s.Editor.Layout!.Carets[s.Editor.Caret].Line);
        s.Editor.HandleKey(EditorKey.End);
        Assert.Equal("and agreed to fund the new", s.Editor.Text.Substring(s.Editor.LineStartForTest(), s.Editor.Caret - s.Editor.LineStartForTest()));
        int clicked = s.HitTest(new System.Windows.Point(60 / 400.0, 1 - (292 + 4) / 400.0));
        Assert.Equal(2, s.Editor.Layout.Carets[clicked].Line);

        // A selection over two lines is drawn as two areas.
        s.Editor.Select(4, 40);
        await s.WhenLaidOutAsync();
        Assert.Equal(2, s.SelectionAreas.Count);
        Assert.All(s.SelectionAreas, a => Assert.Equal(4, a.Length));
        vm.CancelTextEdit();
    }

    [Fact]
    public async Task TypingAndFormatting_AreOneUndoStep_WrittenInTheLooksChosen()
    {
        using var vm = await Open(Document());
        byte[] original = vm.CurrentDocumentBytes()!;
        var s = await Begin(vm);
        var e = s.Editor;

        e.HandleKey(EditorKey.End, EditorModifiers.Control);
        e.Type(" Approved by the board in full.");
        int at = e.Text.IndexOf("Approved", StringComparison.Ordinal);
        e.Select(at, at + "Approved".Length);
        e.HandleKey(EditorKey.B, EditorModifiers.Control);
        s.SetColor(System.Windows.Media.Colors.Red);
        s.SetFontSize(14);
        await s.WhenLaidOutAsync();
        Assert.True(s.IsBold);
        Assert.Equal(14, s.FontSizeAtCaret);
        Assert.Equal(System.Windows.Media.Colors.Red, s.ColorAtCaret);
        Assert.True(s.LineBounds.Count >= 4, "the paragraph re-wrapped onto a fourth line");
        Assert.True(s.Overflows);
        Assert.Contains(s.Glyphs, g => g.Text == "A" && g.Look.Bold);
        Assert.False(vm.CanUndo);

        Assert.True(await vm.CommitTextEditAsync(s));
        Assert.Null(vm.ActiveTextEdit);
        var after = await ReadBack(vm);
        Assert.Equal(e.Text.Replace('\n', ' '), after.Text.Replace('\n', ' '));
        var run = after.Runs.Single(r => after.Text.Substring(r.Start, r.Length).Trim() == "Approved");
        Assert.True(run.Bold);
        Assert.Equal(14, run.FontSize, 1);
        Assert.Equal(new[] { 1.0, 0, 0 }, run.Color.Select(c => Math.Round(c, 2)));
        Assert.All(after.Runs.Where(r => r != run), r => Assert.False(r.Bold));

        await vm.UndoAsync();
        Assert.Equal(original, vm.CurrentDocumentBytes());
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task Saving_WhileAParagraphIsEdited_WritesTheEditFirst()
    {
        string path = Document();
        using var vm = await Open(path);
        var s = await Begin(vm);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.CanSave()); // an open edit can be saved before anything else changed

        s.Editor.Type("Saved: ");
        await vm.SaveAsync();

        Assert.Null(vm.ActiveTextEdit);
        Assert.False(vm.HasUnsavedChanges);
        using var doc = await PdfVectorDocument.OpenAsync(await File.ReadAllBytesAsync(path));
        Assert.StartsWith("Saved: The committee", PdfContentEditor.Read(doc, 1).Texts.Single().Text);
    }

    [Fact]
    public async Task Cancelling_OrChangingNothing_RecordsNothing()
    {
        using var vm = await Open(Document());
        byte[] original = vm.CurrentDocumentBytes()!;

        var s = await Begin(vm);
        s.Editor.Type("lost");
        vm.CancelTextEdit();
        Assert.Null(vm.ActiveTextEdit);
        Assert.False(await vm.CommitTextEditAsync(s)); // ended already

        s = await Begin(vm);
        s.Editor.HandleKey(EditorKey.Right, EditorModifiers.Control);
        s.Editor.SelectAll();
        Assert.False(await vm.CommitTextEditAsync(s));

        // Typing undone inside the edit is no change either.
        s = await Begin(vm);
        s.Editor.Type("abc");
        s.Editor.HandleKey(EditorKey.Z, EditorModifiers.Control);
        Assert.False(s.Editor.IsModified);
        Assert.False(await vm.CommitTextEditAsync(s));

        Assert.False(vm.CanUndo);
        Assert.Equal(original, vm.CurrentDocumentBytes());
    }

    [Fact]
    public async Task ANewAlignment_IsWritten()
    {
        using var vm = await Open(Document());
        var s = await Begin(vm);
        s.AlignCommand.Execute(PdfTextAlignment.Center);
        Assert.Equal(PdfTextAlignment.Center, s.Alignment);
        await s.WhenLaidOutAsync();
        // The shortest line is centred under the longest.
        var lines = s.LineBounds;
        Assert.Equal(lines[0].X + lines[0].Width / 2, lines[2].X + lines[2].Width / 2, 2);

        Assert.True(await vm.CommitTextEditAsync(s));
        Assert.Equal(PdfTextAlignment.Center, (await ReadBack(vm)).Alignment);
        Assert.Equal("Format Text", vm.UndoName.Replace("Undo ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CutAndPaste_GoThroughTheClipboard_AsPlainText()
    {
        using var vm = await Open(Document());
        var clipboard = (FakeClipboard)vm.TextClipboard;
        var s = await Begin(vm);
        var e = s.Editor;
        int at = e.Text.IndexOf("budget", StringComparison.Ordinal);
        e.SelectWordAt(at + 2);
        Assert.True(e.HandleKey(EditorKey.X, EditorModifiers.Control));
        Assert.Equal("budget", clipboard.Text);
        clipboard.Text = "plan";
        Assert.True(e.HandleKey(EditorKey.V, EditorModifiers.Control));
        Assert.Contains("reviewed the plan", e.Text, StringComparison.Ordinal);

        Assert.True(await vm.CommitTextEditAsync(s));
        Assert.Contains("reviewed the plan", (await ReadBack(vm)).Text.Replace('\n', ' '), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATurnedParagraph_HasItsCaretAcrossItsLines()
    {
        using var vm = await Open(Document(turned: true));
        var item = Paragraph(vm);
        Assert.Equal(90, item.AngleDegrees, 1);
        var s = await Begin(vm);
        // The lines run up the page, so the caret lies across it (horizontal as seen).
        var (bottom, top) = s.Caret!.Value;
        Assert.Equal(bottom.Y, top.Y, 6);
        Assert.True(Math.Abs(top.X - bottom.X) > 10 / 400.0);

        // A click on the middle line, part way up it.
        int clicked = s.HitTest(new System.Windows.Point((314 - 4) / 400.0, 1 - 80 / 400.0));
        Assert.Equal(1, s.Editor.Layout!.Carets[clicked].Line);
        s.Editor.MoveTo(clicked);
        s.Editor.Type("X");
        Assert.True(await vm.CommitTextEditAsync(s));
        Assert.Contains("X", (await ReadBack(vm)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWriteDeclinedOrRefused_KeepsTheEditAndItsText()
    {
        using var vm = await Open(Document());
        var s = await Begin(vm);
        s.Editor.Type("Kept ");

        // A signed document: the user says no to editing it. The edit goes on, nothing is written.
        vm.HasSignatures = true;
        int asked = 0;
        vm.ConfirmFunc = (_, _) => { asked++; return false; };
        Assert.False(await vm.CommitTextEditAsync(s));
        Assert.Equal(1, asked);
        Assert.Same(s, vm.ActiveTextEdit);
        Assert.StartsWith("Kept The committee", s.Editor.Text, StringComparison.Ordinal);
        Assert.False(vm.CanUndo);

        // The write is refused (the document may no longer be changed): the edit comes back.
        vm.ConfirmFunc = (_, _) => true;
        vm.DocumentPermissions = PdfEngine.Documents.PdfDocumentPermissions.Unencrypted with { CanModify = false };
        Assert.False(await vm.CommitTextEditAsync(s));
        Assert.Same(s, vm.ActiveTextEdit);
        Assert.StartsWith("Kept ", s.Editor.Text, StringComparison.Ordinal);
        Assert.False(vm.CanUndo);

        // Allowed again: written, as one undo step.
        vm.DocumentPermissions = PdfEngine.Documents.PdfDocumentPermissions.Unencrypted;
        Assert.True(await vm.CommitTextEditAsync(s));
        Assert.Null(vm.ActiveTextEdit);
        Assert.StartsWith("Kept The committee", (await ReadBack(vm)).Text, StringComparison.Ordinal);
        Assert.True(vm.CanUndo);
    }

    [Fact]
    public async Task Closing_WritesTheEditFirst_SoTheSaveOrDiscardPromptCoversIt()
    {
        using var vm = await Open(Document());
        var s = await Begin(vm);
        s.Editor.Type("Unsaved ");
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.HasUnsavedWork);

        // Cancelling the prompt keeps the document open, with the edit written into it.
        int asked = 0;
        vm.ConfirmSaveBeforeClosingFunc = _ => { asked++; return null; };
        Assert.False(await vm.ConfirmDiscardChangesAsync());
        Assert.Equal(1, asked);
        Assert.Null(vm.ActiveTextEdit);
        Assert.True(vm.HasUnsavedChanges);
        Assert.StartsWith("Unsaved The committee", (await ReadBack(vm)).Text, StringComparison.Ordinal);

        // A new edit, then discarding at the prompt: the document may close.
        s = await Begin(vm);
        s.Editor.Type("More ");
        vm.ConfirmSaveBeforeClosingFunc = _ => { asked++; return false; };
        Assert.True(await vm.ConfirmDiscardChangesAsync());
        Assert.Equal(2, asked);
        Assert.Null(vm.ActiveTextEdit);
    }

    [Fact]
    public async Task ANewEdit_BegunWhileTheLastIsWritten_StartsOnTheNewRevision_AndSurvivesIt()
    {
        using var vm = await Open(Document(heading: true));
        var a = await Begin(vm, Paragraph(vm, "Quarterly"));
        a.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        a.Editor.Type(" 2026");
        var oldBody = Paragraph(vm, "The committee");

        // A's write is not awaited before B is begun (a click on B right after the edit of A).
        var writeA = vm.CommitTextEditAsync(a);
        Assert.True(vm.IsWritingTextEdit);
        var b = await vm.BeginTextEditAsync(oldBody);
        Assert.True(await writeA);
        Assert.NotNull(b);
        Assert.Same(b, vm.ActiveTextEdit);
        Assert.NotSame(oldBody, b!.Item); // read again from A's revision
        Assert.Equal(oldBody.Text, b.Item.Text);

        await b.WhenLaidOutAsync();
        b.Editor.Type("Note: ");
        Assert.True(await vm.CommitTextEditAsync(b));
        var texts = await ReadAll(vm);
        Assert.Contains(texts, t => t.Text == "Quarterly report 2026");
        Assert.Contains(texts, t => t.Text.StartsWith("Note: The committee", StringComparison.Ordinal));

        // Two undo steps: B, then A.
        await vm.UndoAsync();
        await vm.UndoAsync();
        Assert.False(vm.CanUndo);
    }
}

internal static class ParagraphEditorTestExtensions
{
    /// <summary>The start of the caret's line in the layout.</summary>
    public static int LineStartForTest(this ParagraphEditor editor) => editor.Layout!.Lines[editor.Layout.Carets[editor.Caret].Line].Start;
}
