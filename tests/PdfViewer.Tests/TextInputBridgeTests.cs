using PdfEngine.Vector.Editing;
using PdfViewer.Editing;
using Xunit;

namespace PdfViewer.Tests;

/// <summary>
/// A soft keyboard's calls on the paragraph editor (the Android app's input connection forwards
/// them): composing and committing words, corrections, deleting around the caret, the composing
/// region, Enter as a new paragraph, emoji kept whole, and typing undo that takes a composed word
/// as one step.
/// </summary>
public class TextInputBridgeTests
{
    private static readonly TextLook Plain = new("Arial", 12, false, false, TextRgb.Black);
    private const char Separator = ParagraphEditor.Separator;

    private static TextInputBridge Bridge(string text, int caret)
    {
        var editor = new ParagraphEditor(text, new[] { new PdfTextRun(0, text.Length, "Arial", "Arial", 12, false, false, new[] { 0.0, 0, 0 }) },
            PdfTextAlignment.Left, Plain);
        editor.MoveTo(caret);
        return new TextInputBridge(editor);
    }

    [Fact]
    public void ComposingAWord_ReplacesTheComposingText_AndCommittingEndsIt()
    {
        var b = Bridge("Hello world", 5);
        b.SetComposingText(" t", 1);
        b.SetComposingText(" th", 1);
        b.SetComposingText(" the", 1);
        Assert.Equal("Hello the world", b.Text);
        Assert.Equal((5, 9), (b.ComposingStart, b.ComposingEnd));
        Assert.Equal(9, b.Editor.Caret);

        b.CommitText(" there", 1);
        Assert.Equal("Hello there world", b.Text);
        Assert.False(b.HasComposing);
        Assert.Equal(11, b.Editor.Caret);

        // The composed word is one typing step.
        Assert.True(b.Editor.Undo());
        Assert.Equal("Hello world", b.Text);
    }

    [Fact]
    public void NewCursorPosition_CountsFromTheEnd_OrFromTheStart()
    {
        var b = Bridge("ab", 1);
        b.CommitText("XY", 1);
        Assert.Equal(3, b.Editor.Caret);
        b.CommitText("Z", 0);
        Assert.Equal("aXYZb", b.Text);
        Assert.Equal(3, b.Editor.Caret);
        b.CommitText("Q", 2);
        Assert.Equal("aXYQZb", b.Text);
        Assert.Equal(5, b.Editor.Caret);
    }

    [Fact]
    public void ACorrection_ReplacesTheRegionTheKeyboardMarked()
    {
        var b = Bridge("Teh cat", 7);
        b.SetComposingRegion(0, 3);
        Assert.Equal((0, 3), (b.ComposingStart, b.ComposingEnd));
        b.CommitText("The", 1);
        Assert.Equal("The cat", b.Text);
        Assert.Equal(3, b.Editor.Caret);
        b.SetComposingRegion(5, 5);
        Assert.False(b.HasComposing);
    }

    [Fact]
    public void CommittedText_ReplacesTheSelection_WhenNothingIsComposed()
    {
        var b = Bridge("Hello world", 0);
        b.SetSelection(6, 11);
        Assert.Equal("world", b.SelectedText);
        b.CommitText("there", 1);
        Assert.Equal("Hello there", b.Text);
        Assert.Equal(11, b.Editor.Caret);
        Assert.False(b.Editor.HasSelection);
    }

    [Fact]
    public void ALineEnd_FromTheKeyboard_EndsTheParagraph()
    {
        var b = Bridge("FirstSecond", 5);
        b.CommitText("\n", 1);
        Assert.Equal("First" + Separator + "Second", b.Editor.Text);
        Assert.Equal("First\nSecond", b.Text);
        Assert.Equal(6, b.Editor.Caret);
    }

    [Fact]
    public void DeletingAroundTheCaret_KeepsTheSelectionOnItsText()
    {
        var b = Bridge("abcdefgh", 0);
        b.SetSelection(3, 5);
        b.DeleteSurroundingText(2, 1);
        Assert.Equal("adegh", b.Text);
        Assert.Equal("de", b.SelectedText);

        var c = Bridge("Hello", 5);
        c.DeleteSurroundingText(1, 0);
        c.DeleteSurroundingText(1, 0);
        Assert.Equal("Hel", c.Text);
        Assert.Equal(3, c.Editor.Caret);
        // More than there is: up to the start.
        c.DeleteSurroundingText(100, 100);
        Assert.Equal("", c.Text);
    }

    [Fact]
    public void DeletingNothingBefore_AtTheEnd_DoesNotThrow()
    {
        var b = Bridge("Hello", 5);
        b.DeleteSurroundingText(0, 0);
        b.DeleteSurroundingText(0, 3);
        Assert.Equal("Hello", b.Text);
        Assert.Equal(5, b.Editor.Caret);
        b.DeleteSurroundingText(1, 0);
        Assert.Equal("Hell", b.Text);
    }

    [Fact]
    public void Deleting_NeverCutsAnEmoji()
    {
        const string smile = "\U0001F600";
        var b = Bridge("a" + smile + "b", 3);
        Assert.Equal(smile, b.TextBeforeCursor(2));
        Assert.Equal("a" + smile, b.TextBeforeCursor(3));
        Assert.Equal("", Bridge(smile, 2).TextBeforeCursor(1));
        b.DeleteSurroundingText(1, 0);
        Assert.Equal("ab", b.Text);
        Assert.Equal(1, b.Editor.Caret);

        var c = Bridge("a" + smile + smile + "b", 1);
        c.DeleteSurroundingTextInCodePoints(0, 2);
        Assert.Equal("ab", c.Text);

        // A selection set in the middle of a pair goes to its start.
        var d = Bridge(smile + "x", 0);
        d.SetSelection(1, 1);
        Assert.Equal(0, d.Editor.Caret);
    }

    [Fact]
    public void DeletingInsideTheComposingText_ShrinksIt()
    {
        var b = Bridge("one ", 4);
        b.SetComposingText("two", 1);
        b.DeleteSurroundingText(1, 0);
        Assert.Equal("one tw", b.Text);
        Assert.Equal((4, 6), (b.ComposingStart, b.ComposingEnd));
        b.DeleteSurroundingText(2, 0);
        Assert.False(b.HasComposing);
    }

    [Fact]
    public void AnAccentComposedOntoItsLetter_LeavesTheCaretAfterIt()
    {
        var b = Bridge("caf", 3);
        b.CommitText("e", 1);
        b.CommitText("́", 1);
        Assert.Equal("café", b.Text);
        Assert.Equal(4, b.Editor.Caret);
    }

    [Fact]
    public void ComposedText_KeepsThePendingFormat()
    {
        var b = Bridge("ab", 1);
        b.Editor.ToggleBold();
        b.SetComposingText("x", 1);
        b.SetComposingText("xy", 1);
        b.CommitText("xyz", 1);
        Assert.Equal("axyzb", b.Text);
        Assert.True(b.Editor.LookAt(1).Bold);
        Assert.True(b.Editor.LookAt(3).Bold);
        Assert.False(b.Editor.LookAt(4).Bold);
    }

    [Fact]
    public void ReadingAroundTheCaret_SeesParagraphEndsAsLineEnds()
    {
        var b = Bridge("One" + Separator + "Two", 5);
        Assert.Equal("One\nT", b.TextBeforeCursor(10));
        Assert.Equal("wo", b.TextAfterCursor(10));
        Assert.Equal("ne\nT", b.TextBeforeCursor(4));
    }

    [Fact]
    public void InInput_IsTrueOnlyWhileTheKeyboardChangesTheEditor()
    {
        var b = Bridge("abc", 3);
        var seen = new List<bool>();
        b.Editor.Changed += (_, _) => seen.Add(b.InInput);
        b.CommitText("d", 1);
        b.Editor.MoveTo(0);
        Assert.Equal(new[] { true, false }, seen);
    }
}
