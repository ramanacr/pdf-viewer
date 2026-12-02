using System;
using System.Collections.Generic;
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
/// Paragraph operations in the viewer: Enter splits the paragraph being edited (Shift+Enter breaks
/// the line), Backspace at its start and Delete at its end join the paragraph above or below, an
/// empty new paragraph is not written, all of an edit is one undo step, and a paragraph that grows
/// over the one below has that one outlined.
/// </summary>
public class ParagraphOperationViewerTests : IDisposable
{
    private const char Break = ParagraphEditor.Separator;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ParagraphOperations_" + Guid.NewGuid().ToString("N"));
    public ParagraphOperationViewerTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A three-line paragraph at 12 pt (14 pt leading), and optionally a second one <paramref name="below"/> pt under its last line.</summary>
    private string Document(double? below = 28)
    {
        var b = new VectorPdfBuilder();
        int font = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        string second = below is { } d ? $"BT /F1 12 Tf 40 {292 - d} Td (Work starts next spring.) Tj ET" : string.Empty;
        b.AddPage("BT /F1 12 Tf 14 TL 40 320 Td (The committee reviewed the budget) Tj T* (and agreed to fund the new) Tj T* (construction of the hall.) Tj ET " + second,
            $"<< /Font << /F1 {font} 0 R >> >>", mediaBox: "[0 0 400 400]");
        string path = Path.Combine(_dir, $"doc{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, b.Build());
        return path;
    }

    private static async Task<MainViewModel> Open(string path)
    {
        var vm = new MainViewModel { ShowMessageBoxAction = (_, _, _, _) => { } };
        await vm.LoadDocumentAsync(path);
        vm.IsEditingContent = true;
        await vm.EnsureEditItemsAsync(vm.Pages[0]);
        return vm;
    }

    private static ContentEditItem Paragraph(MainViewModel vm, string start) =>
        vm.Pages[0].EditItems.Single(i => i.Kind == ContentEditKind.Text && i.Text.StartsWith(start, StringComparison.Ordinal));

    private static async Task<ParagraphEditSession> Begin(MainViewModel vm, string start)
    {
        var session = vm.BeginTextEdit(Paragraph(vm, start));
        Assert.NotNull(session);
        await session!.WhenLaidOutAsync();
        Assert.True(session.Editor.HasLayout, session.Problem);
        return session;
    }

    private static async Task<IReadOnlyList<PdfEditableText>> ReadAll(MainViewModel vm)
    {
        using var doc = await PdfVectorDocument.OpenAsync(vm.CurrentDocumentBytes()!);
        return PdfContentEditor.Read(doc, 1).Texts;
    }

    private static string Flat(string text) => text.Replace('\n', ' ');

    [Fact]
    public async Task Enter_SplitsTheParagraph_TheCaretGoesOnInTheNewOne_AndItIsOneUndoStepWithTheTyping()
    {
        using var vm = await Open(Document(below: null));
        byte[] original = vm.CurrentDocumentBytes()!;
        var s = await Begin(vm, "The");
        var e = s.Editor;
        int at = e.Text.IndexOf("and agreed", StringComparison.Ordinal);
        e.MoveTo(at - 1);
        e.Delete(); // the space the new paragraph would start with
        Assert.True(e.HandleKey(EditorKey.Enter));
        Assert.Equal(at, e.Caret);
        Assert.Equal(Break, e.Text[at - 1]);
        e.Type("So ");
        await s.WhenLaidOutAsync();
        // The caret is on the new paragraph's first line, a blank line below the first paragraph's.
        var layout = e.Layout!;
        Assert.Equal(1, layout.Carets[e.Caret].Line);
        Assert.Equal(320 - 28, layout.Carets[e.Caret].Baseline.Y, 1);

        Assert.True(await vm.CommitTextEditAsync(s));
        var texts = await ReadAll(vm);
        Assert.Equal("The committee reviewed the budget", texts.Single(t => t.Text.StartsWith("The", StringComparison.Ordinal)).Text);
        Assert.Equal("So and agreed to fund the new construction of the hall.", Flat(texts.Single(t => t.Text.StartsWith("So", StringComparison.Ordinal)).Text));
        Assert.Equal("Undo Split Paragraph", vm.UndoName);

        // One step back to the page as it was.
        await vm.UndoAsync();
        Assert.Equal(original, vm.CurrentDocumentBytes());
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task ShiftEnter_BreaksTheLine_InsideTheParagraph()
    {
        using var vm = await Open(Document(below: null));
        var s = await Begin(vm, "The");
        s.Editor.MoveTo(s.Editor.Text.IndexOf("reviewed", StringComparison.Ordinal) + "reviewed".Length);
        s.Editor.Delete();
        Assert.True(s.Editor.HandleKey(EditorKey.Enter, EditorModifiers.Shift));
        Assert.Contains("reviewed\nthe budget", s.Editor.Text, StringComparison.Ordinal);
        Assert.True(await vm.CommitTextEditAsync(s));
        var text = Assert.Single(await ReadAll(vm));
        Assert.StartsWith("The committee reviewed\nthe budget", text.Text, StringComparison.Ordinal);
        Assert.Equal("Undo Edit Text", vm.UndoName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BackspaceAtTheStart_OrDeleteAtTheEnd_JoinsTheParagraphs_InOneUndoStep(bool backspace)
    {
        using var vm = await Open(Document());
        byte[] original = vm.CurrentDocumentBytes()!;
        var s = await Begin(vm, backspace ? "Work" : "The");
        var e = s.Editor;
        if (backspace)
        {
            Assert.True(e.HandleKey(EditorKey.Backspace));
            Assert.Equal(Paragraph(vm, "The").Id, e.FrameId);
        }
        else
        {
            Assert.True(e.HandleKey(EditorKey.End, EditorModifiers.Control));
            Assert.True(e.HandleKey(EditorKey.Delete));
            Assert.Equal(new[] { Paragraph(vm, "Work").Id }, e.JoinedIds);
        }
        int join = "The committee reviewed the budget and agreed to fund the new construction of the hall.".Length;
        Assert.Equal(join, e.Caret);
        Assert.Equal("The committee reviewed the budget and agreed to fund the new construction of the hall.Work starts next spring.", Flat(e.Text));
        e.Type(" ");
        await s.WhenLaidOutAsync();
        Assert.Empty(s.Overlapped);

        Assert.True(await vm.CommitTextEditAsync(s));
        var text = Assert.Single(await ReadAll(vm));
        Assert.Equal("The committee reviewed the budget and agreed to fund the new construction of the hall. Work starts next spring.", Flat(text.Text));
        Assert.Equal("Undo Join Paragraphs", vm.UndoName);
        await vm.UndoAsync();
        Assert.Equal(original, vm.CurrentDocumentBytes());
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task WithNoParagraphToJoin_NothingHappens()
    {
        using var vm = await Open(Document(below: null));
        var s = await Begin(vm, "The");
        Assert.True(s.Editor.HandleKey(EditorKey.Backspace));
        s.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        Assert.True(s.Editor.HandleKey(EditorKey.Delete));
        Assert.False(s.Editor.IsModified);
        Assert.Empty(s.Editor.JoinedIds);
        Assert.False(await vm.CommitTextEditAsync(s));
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task AnEmptyNewParagraph_WritesNothing_ATypedOneIsWrittenInTheLook()
    {
        using var vm = await Open(Document(below: null));
        var s = await Begin(vm, "The");
        s.NewParagraphBelowCommand.Execute(null);
        await s.WhenLaidOutAsync();
        Assert.Equal(3, s.Editor.Layout!.Carets[s.Editor.Caret].Line); // the caret has its line below
        Assert.False(s.Editor.IsModified);
        Assert.False(await vm.CommitTextEditAsync(s));
        Assert.False(vm.CanUndo);

        s = await Begin(vm, "The");
        s.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        s.Editor.HandleKey(EditorKey.Enter);
        s.Editor.Type("Approved.");
        Assert.True(await vm.CommitTextEditAsync(s));
        var added = (await ReadAll(vm)).Single(t => t.Text == "Approved.");
        Assert.Equal((12.0, false), (Math.Round(added.FontSize, 1), added.Bold));
        Assert.Equal("Undo Split Paragraph", vm.UndoName);
    }

    [Fact]
    public async Task AParagraphGrowingOverTheOneBelow_HasThatOneOutlined()
    {
        using var vm = await Open(Document(below: 24));
        var s = await Begin(vm, "The");
        var below = Paragraph(vm, "Work");
        Assert.Empty(s.Overlapped);
        s.Editor.HandleKey(EditorKey.End, EditorModifiers.Control);
        s.Editor.Type(" The hall will seat four hundred people, open in the autumn of next year, and be let for concerts, lectures and meetings.");
        await s.WhenLaidOutAsync();
        Assert.True(s.Overflows);
        Assert.Contains(below, s.Overlapped);
        Assert.True(below.IsOverlapped);

        // Written, the paragraph below (read again) is still outlined.
        Assert.True(await vm.CommitTextEditAsync(s));
        Assert.True(Paragraph(vm, "Work").IsOverlapped);
        Assert.Contains("outlined", vm.StatusText, StringComparison.Ordinal);
    }
}
