using System;
using System.Collections.Generic;
using System.Linq;
using PdfEngine.Geometry;
using PdfEngine.Vector.Editing;
using PdfViewer.Editing;
using Xunit;

namespace PdfViewer.Tests;

/// <summary>
/// The paragraph editor without its window: typing, deleting, moving and selecting as in a word
/// processor, the clipboard, formatting the selection or the text typed next, alignment, typing undo,
/// and the edit it makes. Lines come from a made-up layout (a monospaced font, ten units a character).
/// </summary>
public class ParagraphEditorTests
{
    private static readonly TextLook Plain = new("Arial", 12, false, false, TextRgb.Black);

    private sealed class FakeClipboard : ITextClipboard
    {
        public string? Text { get; set; }
        public string? GetText() => Text;
        public void SetText(string text) => Text = text;
    }

    private static ParagraphEditor Editor(string text, ITextClipboard? clipboard = null, int width = 1000, double angle = 0, params PdfTextRun[] runs)
    {
        var editor = new ParagraphEditor(text, runs.Length > 0 ? runs : new[] { Run(0, text.Length) }, PdfTextAlignment.Left, Plain, clipboard);
        Relayout(editor, width, angle);
        return editor;
    }

    private static PdfTextRun Run(int start, int length, bool bold = false, double size = 12) =>
        new(start, length, bold ? "Arial-Bold" : "Arial", "Arial", size, bold, false, new[] { 0.0, 0, 0 });

    private static void Relayout(ParagraphEditor editor, int width = 1000, double angle = 0) => editor.SetLayout(FakeLayout.Of(editor.Text, width, angle));

    private static void Keys(ParagraphEditor editor, params (EditorKey Key, EditorModifiers Modifiers)[] keys)
    {
        foreach (var (key, modifiers) in keys) Assert.True(editor.HandleKey(key, modifiers), $"{modifiers}+{key} is handled");
    }

    /// <summary>Three lines at 22 characters: "The committee reviewed" / "the budget, then" / "agreed to fund it".</summary>
    private const string Wrapped = "The committee reviewed the budget, then agreed to fund it";

    private const EditorModifiers Ctrl = EditorModifiers.Control, Shift = EditorModifiers.Shift, None = EditorModifiers.None;

    [Fact]
    public void Typing_InsertsAtTheCaret_AndReplacesTheSelection()
    {
        var e = Editor("Hello world");
        e.MoveTo(5);
        e.Type(",");
        Assert.Equal("Hello, world", e.Text);
        Assert.Equal(6, e.Caret);

        e.Select(7, 12);
        Assert.Equal("world", e.SelectedText);
        e.Type("there");
        Assert.Equal("Hello, there", e.Text);
        Assert.False(e.HasSelection);
        Assert.True(e.IsModified);
        // Control characters are not text; Shift+Enter is a line break, Tab a space.
        e.Type("\u0002");
        Assert.Equal("Hello, there", e.Text);
        Keys(e, (EditorKey.Enter, Shift), (EditorKey.Tab, None));
        Assert.Equal("Hello, there\n ", e.Text);
    }

    [Fact]
    public void ArrowKeys_MoveByCharacterAndByWord_ShiftExtends_AndAPlainArrowCollapsesTheSelection()
    {
        var e = Editor("The quick, brown fox");
        Keys(e, (EditorKey.Right, Ctrl));
        Assert.Equal(4, e.Caret); // the start of "quick"
        Keys(e, (EditorKey.Right, Ctrl));
        Assert.Equal(9, e.Caret); // the comma is a word of its own
        Keys(e, (EditorKey.Right, Ctrl), (EditorKey.Right, Ctrl));
        Assert.Equal(17, e.Caret);
        Keys(e, (EditorKey.Left, Ctrl));
        Assert.Equal(11, e.Caret);

        Keys(e, (EditorKey.Right, Ctrl | Shift));
        Assert.Equal("brown ", e.SelectedText);
        Keys(e, (EditorKey.Left, Shift));
        Assert.Equal("brown", e.SelectedText);
        Keys(e, (EditorKey.Left, None));
        Assert.Equal((11, false), (e.Caret, e.HasSelection));
        Keys(e, (EditorKey.Right, Shift), (EditorKey.Right, Shift), (EditorKey.Right, None));
        Assert.Equal((13, false), (e.Caret, e.HasSelection));

        Keys(e, (EditorKey.End, Ctrl));
        Assert.Equal(e.Text.Length, e.Caret);
        Keys(e, (EditorKey.Home, Ctrl | Shift));
        Assert.Equal(e.Text, e.SelectedText);
        Keys(e, (EditorKey.Left, None));
        Assert.Equal(0, e.Caret);
        Keys(e, (EditorKey.Left, None));
        Assert.Equal(0, e.Caret);
    }

    [Fact]
    public void HomeAndEnd_GoToTheWrappedLinesEnds_UpAndDownKeepTheColumn()
    {
        var e = Editor(Wrapped, width: 22);
        Assert.Equal(new[] { "The committee reviewed", "the budget, then", "agreed to fund it" },
            e.Layout!.Lines.Select(l => e.Text.Substring(l.Start, l.Length)));

        e.MoveTo(8); // in "committee"
        Keys(e, (EditorKey.End, None));
        Assert.Equal(22, e.Caret);
        Keys(e, (EditorKey.Home, None));
        Assert.Equal(0, e.Caret);

        e.MoveTo(20); // column 20 of the first line
        Keys(e, (EditorKey.Down, None));
        Assert.Equal(23 + 16, e.Caret); // the second line is shorter: its end
        Keys(e, (EditorKey.Down, None));
        Assert.Equal(40 + 17, e.Caret); // column 20 again: the third line is 17 long, so its end
        e.MoveTo(40 + 16);
        Keys(e, (EditorKey.Up, None), (EditorKey.Up, None));
        Assert.Equal(16, e.Caret); // back to column 16, through the short line
        Keys(e, (EditorKey.Up, None));
        Assert.Equal(0, e.Caret);

        e.MoveTo(5);
        Keys(e, (EditorKey.Down, Shift));
        Assert.Equal(e.Text.Substring(5, 23), e.SelectedText);
        e.MoveTo(41);
        Keys(e, (EditorKey.Down, None));
        Assert.Equal(e.Text.Length, e.Caret);
    }

    [Fact]
    public void WithoutALayout_LinesEndAtLineBreaks()
    {
        var e = new ParagraphEditor("Jane Doe\n12 High St", Array.Empty<PdfTextRun>(), PdfTextAlignment.Left, Plain);
        e.MoveTo(3);
        Keys(e, (EditorKey.End, None));
        Assert.Equal(8, e.Caret);
        Keys(e, (EditorKey.Down, None));
        Assert.Equal(17, e.Caret);
        Keys(e, (EditorKey.Home, None));
        Assert.Equal(9, e.Caret);
        Assert.Null(e.CaretLine());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(30)]
    public void Clicks_FindTheNearestCaretPosition_OnTheLineClicked(double angle)
    {
        var e = Editor(Wrapped, width: 22, angle: angle);
        // Between "m" and "m" of "committee" (column 6 of line 0), and right of the second line's end.
        Assert.Equal(6, e.HitTest(FakeLayout.Point(6.3, 0, 3, angle)));
        Assert.Equal(23 + 16, e.HitTest(FakeLayout.Point(30, 1, 1, angle)));
        // Above the paragraph: its first line; well below: its last.
        Assert.Equal(0, e.HitTest(FakeLayout.Point(-2, 0, 40, angle)));
        Assert.Equal(40 + 3, e.HitTest(FakeLayout.Point(2.6, 2, -30, angle)));

        // The caret is drawn across its line, and a selection over two lines is two areas.
        e.MoveTo(6);
        var caret = e.CaretLine()!.Value;
        var expected = FakeLayout.Point(6, 0, 8, angle);
        Assert.Equal(expected.X, caret.Top.X, 6);
        Assert.Equal(expected.Y, caret.Top.Y, 6);
        e.Select(4, 30);
        Assert.Equal(2, e.SelectionAreas().Count);
    }

    [Fact]
    public void DoubleClick_SelectsAWord_CtrlA_Everything()
    {
        var e = Editor("Invoice total: 120 dollars");
        e.SelectWordAt(e.Text.IndexOf("tal", StringComparison.Ordinal));
        Assert.Equal("total", e.SelectedText);
        e.SelectWordAt(e.Text.IndexOf("120", StringComparison.Ordinal) + 1);
        Assert.Equal("120", e.SelectedText);
        Keys(e, (EditorKey.A, Ctrl));
        Assert.Equal(e.Text, e.SelectedText);
        Assert.False(e.HandleKey(EditorKey.A, None)); // a plain letter is typed text
    }

    [Fact]
    public void BackspaceAndDelete_ByCharacterAndByWord()
    {
        var e = Editor("one two three");
        e.MoveTo(7);
        Keys(e, (EditorKey.Backspace, None));
        Assert.Equal("one tw three", e.Text);
        Keys(e, (EditorKey.Backspace, Ctrl));
        Assert.Equal("one  three", e.Text);
        Keys(e, (EditorKey.Delete, Ctrl));
        Assert.Equal("one three", e.Text);
        Keys(e, (EditorKey.Delete, None));
        Assert.Equal("one hree", e.Text);
        e.Select(0, 4);
        Keys(e, (EditorKey.Backspace, None));
        Assert.Equal("hree", e.Text);
        e.MoveTo(0);
        Keys(e, (EditorKey.Backspace, None));
        Assert.Equal("hree", e.Text);
    }

    [Fact]
    public void Clipboard_CutCopyPaste_AsPlainText()
    {
        var clipboard = new FakeClipboard();
        var e = Editor("Jane Doe\n12 High St", clipboard);
        e.Select(5, 11);
        Keys(e, (EditorKey.C, Ctrl));
        Assert.Equal("Doe" + Environment.NewLine + "12", clipboard.Text);
        Assert.Equal("Jane Doe\n12 High St", e.Text);
        Keys(e, (EditorKey.X, Ctrl));
        Assert.Equal("Jane  High St", e.Text);
        e.MoveTo(e.Text.Length);
        clipboard.Text = " Road\r\nSpringfield\tUSA";
        Keys(e, (EditorKey.V, Ctrl));
        Assert.Equal("Jane  High St Road\nSpringfield USA", e.Text);
        Assert.Equal(e.Text.Length, e.Caret);
        // Ctrl+Insert, Shift+Insert, Shift+Delete.
        e.Select(0, 4);
        Keys(e, (EditorKey.Insert, Ctrl));
        Assert.Equal("Jane", clipboard.Text);
        Keys(e, (EditorKey.Delete, Shift));
        Keys(e, (EditorKey.Insert, Shift));
        Assert.StartsWith("Jane  High", e.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainEdits_HaveNoStyles_SoTheyWriteWhatAPlainReplacementWrites()
    {
        var e = Editor("Hello world");
        e.MoveTo(11);
        e.Type("!");
        var edit = e.ToEdit(1);
        Assert.Equal((1, 0, "Hello world!"), (edit.PageNumber, edit.TextId, edit.NewText));
        Assert.Null(edit.Joins);
        Assert.Null(edit.Styles);
        Assert.Null(edit.Alignment);

        // Bold on and off again changes nothing.
        e.Select(0, 5);
        Keys(e, (EditorKey.B, Ctrl));
        Assert.Single(e.Styles());
        Keys(e, (EditorKey.B, Ctrl));
        Assert.Empty(e.Styles());
        Assert.Null(e.ToEdit(1).Styles);
    }

    [Fact]
    public void FormattingTheSelection_GivesOnlyItANewLook()
    {
        var e = Editor("Plain words bold words", runs: new[] { Run(0, 12), Run(12, 10, bold: true) });
        e.Select(0, 5);
        Keys(e, (EditorKey.B, Ctrl), (EditorKey.I, Ctrl));
        e.Format(new TextFormat(Size: 14, Color: new TextRgb(1, 0, 0), FontFamily: "Georgia"));
        var range = Assert.Single(e.Styles());
        Assert.Equal((0, 5), (range.Start, range.Length));
        Assert.Equal((true, true, 14.0, "Georgia"), (range.Style.Bold, range.Style.Italic, range.Style.Size, range.Style.FontFamily));
        Assert.Equal(new[] { 1.0, 0, 0 }, range.Style.Color);
        Assert.Equal(new TextLook("Georgia", 14, true, true, new TextRgb(1, 0, 0)), e.LookAt(0));
        Assert.Equal(Plain, e.LookAt(5));

        // A selection over plain and bold text is neither (mixed); bold makes all of it bold: only the plain part changes.
        e.Select(8, 16);
        Assert.Null(e.CurrentLook().Bold);
        Assert.Equal(12, e.CurrentLook().Size);
        Keys(e, (EditorKey.B, Ctrl));
        Assert.True(e.CurrentLook().Bold);
        Assert.Equal(new[] { (0, 5), (8, 4) }, e.Styles().Select(r => (r.Start, r.Length)));
        Keys(e, (EditorKey.B, Ctrl));
        Assert.False(e.CurrentLook().Bold);
        Assert.Equal(new[] { (0, 5), (12, 4) }, e.Styles().Select(r => (r.Start, r.Length)));
    }

    [Fact]
    public void FormattingWithNothingSelected_IsForTheTextTypedNext()
    {
        var e = Editor("Hello world");
        e.MoveTo(5);
        Keys(e, (EditorKey.B, Ctrl));
        Assert.True(e.CurrentLook().Bold);
        Assert.Empty(e.Styles());
        e.Type(" big");
        e.Type("ger");
        var range = Assert.Single(e.Styles());
        Assert.Equal((5, 7, true), (range.Start, range.Length, range.Style.Bold));
        // Typed text takes the look of the text before it: still bold.
        Assert.True(e.CurrentLook().Bold);

        // A pending format goes when the caret moves.
        e.MoveTo(0);
        e.Format(new TextFormat(Color: new TextRgb(0, 0, 1)));
        Assert.Equal(new TextRgb(0, 0, 1), e.CurrentLook().Color);
        Keys(e, (EditorKey.Right, None));
        Assert.Equal(TextRgb.Black, e.CurrentLook().Color);
        e.Type("x");
        Assert.Equal(TextRgb.Black, e.LookAt(1).Color);
    }

    [Fact]
    public void Alignment_IsPartOfTheEdit_OnlyWhenItChanged()
    {
        var e = Editor("Centred heading");
        e.SetAlignment(PdfTextAlignment.Center);
        Assert.True(e.IsModified);
        Assert.Equal(PdfTextAlignment.Center, e.ToEdit(1).Alignment);
        Assert.Equal("Centred heading", e.ToEdit(1).NewText);
        e.SetAlignment(PdfTextAlignment.Left);
        Assert.False(e.IsModified);
        Assert.Null(e.ToEdit(1).Alignment);

        // The word processor's keys: Ctrl+R, E, J, L.
        Keys(e, (EditorKey.R, Ctrl));
        Assert.Equal(PdfTextAlignment.Right, e.Alignment);
        Keys(e, (EditorKey.J, Ctrl));
        Assert.Equal(PdfTextAlignment.Justified, e.Alignment);
        Keys(e, (EditorKey.E, Ctrl));
        Assert.Equal(PdfTextAlignment.Center, e.Alignment);
        Keys(e, (EditorKey.L, Ctrl));
        Assert.Equal(PdfTextAlignment.Left, e.Alignment);
        Assert.False(e.HandleKey(EditorKey.E, None));
    }

    [Fact]
    public void TypingIsOneUndoStep_UntilTheCaretMovesOrTheTextIsFormatted()
    {
        var e = Editor("Hello");
        e.MoveTo(5);
        foreach (char c in " world") e.Type(c.ToString());
        Keys(e, (EditorKey.Backspace, None), (EditorKey.Backspace, None));
        e.MoveTo(0);
        e.Type("Oh");
        e.Type(" ");
        Assert.Equal("Oh Hello wor", e.Text);

        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Hello wor", e.Text);
        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Hello world", e.Text);
        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Hello", e.Text);
        Assert.False(e.CanUndo);
        Assert.False(e.Undo());
        Assert.False(e.IsModified);

        Keys(e, (EditorKey.Y, Ctrl));
        Assert.Equal("Hello world", e.Text);
        Keys(e, (EditorKey.Z, Ctrl | Shift));
        Assert.Equal("Hello wor", e.Text);

        // A format is a step of its own, and a new edit clears what could be redone.
        e.Select(0, 5);
        Keys(e, (EditorKey.I, Ctrl));
        e.MoveTo(9);
        e.Type("k");
        Assert.False(e.CanRedo);
        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Hello wor", e.Text);
        Assert.True(e.LookAt(0).Italic);
        Keys(e, (EditorKey.Z, Ctrl));
        Assert.False(e.LookAt(0).Italic);
    }

    [Fact]
    public void TheTextIsKept_AsTheEngineLaysItOut()
    {
        var e = Editor("Cafe\r\nBar\tbaz");
        Assert.Equal("Cafe\nBar baz", e.Text);
        e.MoveTo(4);
        e.Type("́"); // a combining acute accent after the "e"
        Assert.Equal("Café\nBar baz", e.Text);
        Assert.Equal(4, e.Caret);
    }

    [Fact]
    public void Glyphs_AreWhereTheLayoutPutsThem_InTheirLooks()
    {
        var e = Editor("ab cd", runs: new[] { Run(0, 3), Run(3, 2, bold: true) });
        var glyphs = e.Glyphs();
        Assert.Equal(new[] { "a", "b", "c", "d" }, glyphs.Select(g => g.Text));
        Assert.Equal(FakeLayout.Point(3, 0, 0, 0), glyphs[2].Origin);
        Assert.True(glyphs[2].Look.Bold);
        Assert.False(glyphs[0].Look.Bold);
    }

    // ------------------------------------------------------------------ paragraphs

    private const char Break = ParagraphEditor.Separator;

    [Fact]
    public void Enter_SplitsTheParagraph_ShiftEnterBreaksTheLine_AndUndoJoinsItAgain()
    {
        var e = Editor("Hello world");
        e.MoveTo(5);
        Keys(e, (EditorKey.Enter, None));
        Assert.Equal("Hello" + Break + " world", e.Text);
        Assert.Equal(6, e.Caret); // at the start of the new paragraph
        Assert.Equal("Hello" + Break + " world", e.ToEdit(1).NewText);
        Assert.True(e.IsModified);
        Relayout(e);
        Assert.Equal(1, e.Layout!.Carets[e.Caret].Line);

        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Hello world", e.Text);
        Assert.False(e.IsModified);

        e.MoveTo(5);
        Keys(e, (EditorKey.Enter, Shift));
        Assert.Equal("Hello\n world", e.Text);
    }

    [Fact]
    public void AnEmptyNewParagraph_IsNotWritten_UntilSomethingIsTypedInIt()
    {
        var e = Editor("Hello world");
        Keys(e, (EditorKey.End, Ctrl), (EditorKey.Enter, None));
        Assert.Equal("Hello world" + Break, e.Text);
        Assert.Equal("Hello world" + Break, e.ToLayoutEdit(1).NewText); // laid out, so the caret has its line
        Assert.Equal("Hello world", e.ToEdit(1).NewText);
        Assert.False(e.IsModified);
        e.Type("New");
        Assert.Equal("Hello world" + Break + "New", e.ToEdit(1).NewText);
        Assert.True(e.IsModified);

        // Enter at the start, or twice: the empty paragraphs are left out.
        e.MoveTo(0);
        Keys(e, (EditorKey.Enter, None));
        e.MoveTo(e.Text.IndexOf("New", StringComparison.Ordinal));
        Keys(e, (EditorKey.Enter, None));
        Assert.Equal(Break + "Hello world" + Break + Break + "New", e.Text);
        Assert.Equal("Hello world" + Break + "New", e.ToEdit(1).NewText);

        // Two empty paragraphs at the end: neither is written.
        var twice = Editor("Hello");
        Keys(twice, (EditorKey.End, Ctrl), (EditorKey.Enter, None), (EditorKey.Enter, None));
        Assert.Equal("Hello", twice.ToEdit(1).NewText);
        Assert.False(twice.IsModified);
    }

    [Fact]
    public void ANewParagraphBelow_EndsTheParagraphTheCaretIsIn()
    {
        var e = Editor("First" + Break + "Second");
        e.MoveTo(2);
        e.NewParagraphBelow();
        Assert.Equal("First" + Break + Break + "Second", e.Text);
        Assert.Equal(6, e.Caret);
        e.Type("Middle");
        Assert.Equal("First" + Break + "Middle" + Break + "Second", e.ToEdit(1).NewText);
        // Typed text takes the look of the text before it.
        Assert.Equal(e.LookAt(0), e.LookAt(6));
    }

    private static ParagraphSource Source(int id, string text, bool bold = false) =>
        new(id, text, new[] { Run(0, text.Length, bold) }, PdfTextAlignment.Left);

    [Fact]
    public void BackspaceAtTheStart_JoinsTheParagraphAbove_DeleteAtTheEnd_TheOneBelow()
    {
        var e = new ParagraphEditor("Middle.", new[] { Run(0, 7) }, PdfTextAlignment.Center, Plain, textId: 5);
        var asked = new List<(int, bool)>();
        e.FindParagraph = (id, below) =>
        {
            asked.Add((id, below));
            return (id, below) switch
            {
                (5, false) => Source(4, "Above, bold. ", bold: true),
                (5, true) => Source(6, " Below."),
                _ => null,
            };
        };
        Keys(e, (EditorKey.Backspace, None));
        Assert.Equal("Above, bold. Middle.", e.Text);
        Assert.Equal(13, e.Caret); // at the join
        Assert.Equal(4, e.FrameId);
        Assert.Equal(new[] { 5 }, e.JoinedIds);
        Assert.Equal(PdfTextAlignment.Left, e.Alignment); // the first paragraph's
        Assert.True(e.LookAt(0).Bold);
        Assert.False(e.LookAt(13).Bold);

        Keys(e, (EditorKey.End, Ctrl), (EditorKey.Delete, None));
        Assert.Equal("Above, bold. Middle. Below.", e.Text);
        Assert.Equal(20, e.Caret);
        var edit = e.ToEdit(1);
        Assert.Equal((4, "Above, bold. Middle. Below."), (edit.TextId, edit.NewText));
        Assert.Equal(new[] { 5, 6 }, edit.Joins);
        Assert.Null(edit.Styles); // each character keeps the look the engine gives it from its own paragraph
        Assert.Null(edit.Alignment);
        Assert.True(e.IsModified);
        Assert.Equal(new[] { (5, false), (5, true) }, asked);

        // Nothing more above (4) or below (6): nothing happens.
        Keys(e, (EditorKey.End, Ctrl), (EditorKey.Delete, None), (EditorKey.Home, Ctrl), (EditorKey.Backspace, None));
        Assert.Equal("Above, bold. Middle. Below.", e.Text);
        Assert.Equal(new[] { (6, true), (4, false) }, asked.Skip(2));

        // Undo takes the joins back one at a time.
        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Above, bold. Middle.", e.Text);
        Assert.Equal(new[] { 5 }, e.JoinedIds);
        Keys(e, (EditorKey.Z, Ctrl));
        Assert.Equal("Middle.", e.Text);
        Assert.Equal((5, PdfTextAlignment.Center), (e.FrameId, e.Alignment));
        Assert.Empty(e.JoinedIds);
        Assert.False(e.IsModified);
    }

    [Fact]
    public void AJoinSplitAgainWhereItWasMade_IsNoChange()
    {
        var e = new ParagraphEditor("Middle.", new[] { Run(0, 7) }, PdfTextAlignment.Left, Plain, textId: 5);
        e.FindParagraph = (id, below) => (id, below) switch
        {
            (5, false) => Source(4, "Above."),
            (5, true) => Source(6, "Below."),
            _ => null,
        };
        Keys(e, (EditorKey.Backspace, None), (EditorKey.Enter, None));
        Assert.Equal("Above." + PdfContentEditor.ParagraphSeparator + "Middle.", e.Text);
        Assert.False(e.IsModified);
        Assert.False(e.IsTextModified);

        Keys(e, (EditorKey.End, Ctrl), (EditorKey.Delete, None));
        Assert.True(e.IsModified);
        Keys(e, (EditorKey.Enter, None));
        Assert.False(e.IsModified); // both joins split again: the page's three paragraphs as they are

        e.Type("x");
        Assert.True(e.IsModified);
    }

    [Fact]
    public void VerticalParagraphs_AreNotJoined()
    {
        var top = new PlacedContent(1, new PdfRect(100, 500, 200, 40), 0, true);
        var below = new PlacedContent(2, new PdfRect(100, 400, 200, 40), 0, true);
        Assert.Equal(2, ParagraphNeighbours.Find(top, new[] { below }, below: true));
        Assert.Null(ParagraphNeighbours.Find(top with { Vertical = true }, new[] { below }, below: true));
        Assert.Null(ParagraphNeighbours.Find(top, new[] { below with { Vertical = true } }, below: true));
    }

    [Fact]
    public void WithNoParagraphToJoin_BackspaceAndDeleteAtTheEnds_DoNothing()
    {
        var e = Editor("Alone");
        e.FindParagraph = (_, _) => null;
        Keys(e, (EditorKey.Backspace, None));
        e.MoveTo(5);
        Keys(e, (EditorKey.Delete, None), (EditorKey.Delete, Ctrl));
        Assert.Equal("Alone", e.Text);
        Assert.False(e.CanUndo);
        Assert.Null(e.ToEdit(1).Joins);
    }

    [Fact]
    public void ParagraphBreaks_AreLineEnds_ForMovesAndCopies()
    {
        var clipboard = new FakeClipboard();
        var e = Editor("One two" + Break + "three", clipboard);
        e.MoveTo(2);
        Keys(e, (EditorKey.End, None));
        Assert.Equal(7, e.Caret);
        Keys(e, (EditorKey.Right, Ctrl));
        Assert.Equal(8, e.Caret);
        Keys(e, (EditorKey.Down, None));
        Assert.Equal(e.Text.Length, e.Caret);
        e.SelectAll();
        Keys(e, (EditorKey.C, Ctrl));
        Assert.Equal("One two" + Environment.NewLine + "three", clipboard.Text);
    }
}

/// <summary>
/// A paragraph laid out in a monospaced font: ten units a character, lines twenty units apart, wrapped
/// after a space once a line would pass <c>width</c> characters, in a frame turned by an angle.
/// Caret stops and lines are as the engine's preview gives them.
/// </summary>
internal static class FakeLayout
{
    private const double Ascent = 8, Descent = 2;

    /// <summary>The point <paramref name="column"/> characters along line <paramref name="line"/>, <paramref name="up"/> units above its baseline.</summary>
    public static PdfPoint Point(double column, int line, double up, double angle)
    {
        double s = column * 10, t = -20 * line + up, a = angle * Math.PI / 180;
        return new PdfPoint(50 + s * Math.Cos(a) - t * Math.Sin(a), 300 + s * Math.Sin(a) + t * Math.Cos(a));
    }

    public static PdfTextPreview Of(string text, int width, double angle)
    {
        var lines = new List<(int Start, int Length)>();
        for (int p = 0; ;)
        {
            int segmentEnd = text.IndexOfAny(new[] { '\n', ParagraphEditor.Separator }, p);
            if (segmentEnd < 0) segmentEnd = text.Length;
            int start = p;
            while (segmentEnd - start > width)
            {
                int space = text.LastIndexOf(' ', start + width, width);
                if (space <= start) space = text.IndexOf(' ', start + width);
                if (space < 0 || space >= segmentEnd) break;
                lines.Add((start, space - start));
                start = space + 1;
            }
            lines.Add((start, segmentEnd - start));
            if (segmentEnd >= text.Length) break;
            p = segmentEnd + 1;
        }
        var stops = new PdfCaretStop[text.Length + 1];
        for (int l = lines.Count - 1; l >= 0; l--)
            for (int c = lines[l].Start; c <= lines[l].Start + lines[l].Length; c++)
                stops[c] ??= new PdfCaretStop(c, l, Point(c - lines[l].Start, l, 0, angle), Point(c - lines[l].Start, l, Ascent, angle), Point(c - lines[l].Start, l, -Descent, angle));
        var preview = new PdfTextPreview
        {
            Text = text,
            Carets = stops,
            Lines = lines.Select((l, i) => new PdfPreviewLine(l.Start, l.Length, Point(0, i, 0, angle), Point(l.Length, i, 0, angle), Ascent, Descent,
                Box(Point(0, i, -Descent, angle), Point(l.Length, i, Ascent, angle)))).ToList(),
        };
        return preview;
    }

    private static PdfRect Box(PdfPoint a, PdfPoint b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
