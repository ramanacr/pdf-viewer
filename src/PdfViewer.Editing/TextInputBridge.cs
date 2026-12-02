namespace PdfViewer.Editing;

/// <summary>
/// What a soft keyboard (an input method) does to a <see cref="ParagraphEditor"/>, without any
/// platform: committed and composing text, the composing region, deleting around the caret and
/// setting the selection, in the UTF-16 offsets of the text the input method sees. That text is the
/// editor's with paragraph ends as '\n' (one character each, so offsets are the editor's); a '\n' the
/// input method sends ends the paragraph (Enter), as the keyboard's Enter key does. A host forwards
/// its input connection's calls here and reports the selection and composing region back to the
/// input method after them.
/// </summary>
/// <remarks>
/// The editor keeps its text composed (NFC) and cleaned (tabs as spaces), so what is put in can come
/// out shorter than it went in: offsets are taken from the editor after every call, never computed
/// from the text sent. A surrogate pair (an emoji) is never split: a deletion that would cut one
/// takes all of it.
/// </remarks>
public sealed class TextInputBridge
{
    public TextInputBridge(ParagraphEditor editor) => Editor = editor ?? throw new ArgumentNullException(nameof(editor));

    public ParagraphEditor Editor { get; }

    /// <summary>The start of the text being composed (a word the keyboard has not committed yet), or -1.</summary>
    public int ComposingStart { get; private set; } = -1;

    /// <summary>The end of the text being composed, or -1.</summary>
    public int ComposingEnd { get; private set; } = -1;

    public bool HasComposing => ComposingStart >= 0 && ComposingEnd > ComposingStart;

    /// <summary>True while a call of the input method changes the editor (its changes are its own; anything else must restart the input).</summary>
    public bool InInput { get; private set; }

    /// <summary>The text as the input method sees it: paragraph ends as '\n'.</summary>
    public string Text => Editor.Text.Replace(ParagraphEditor.Separator, '\n');

    public int SelectionStart => Editor.SelectionStart;

    public int SelectionEnd => Editor.SelectionEnd;

    /// <summary>Text the input method sends, as the editor takes it: its line ends end paragraphs.</summary>
    private static string FromInput(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', ParagraphEditor.Separator);

    // ------------------------------------------------------------------ reading

    /// <summary>At most <paramref name="length"/> characters before the selection (never half a surrogate pair).</summary>
    public string TextBeforeCursor(int length)
    {
        string text = Text;
        int end = Math.Clamp(SelectionStart, 0, text.Length);
        int start = Math.Max(0, end - Math.Max(0, length));
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1])) start++;
        return text[start..Math.Max(start, end)];
    }

    /// <summary>At most <paramref name="length"/> characters after the selection (never half a surrogate pair).</summary>
    public string TextAfterCursor(int length)
    {
        string text = Text;
        int start = Math.Clamp(SelectionEnd, 0, text.Length);
        int end = (int)Math.Min(text.Length, (long)start + Math.Max(0, length));
        if (end < text.Length && end > 0 && char.IsLowSurrogate(text[end]) && char.IsHighSurrogate(text[end - 1])) end--;
        return text[start..Math.Max(start, end)];
    }

    public string SelectedText => Text[SelectionStart..SelectionEnd];

    // ------------------------------------------------------------------ writing

    /// <summary>
    /// Text committed: replaces the composing text (or the selection when nothing is composed); the
    /// caret goes <paramref name="newCursorPosition"/> from its end when positive (1: just after it),
    /// from its start otherwise. Nothing is composed afterwards.
    /// </summary>
    public void CommitText(string text, int newCursorPosition) => Put(text ?? "", newCursorPosition, composing: false);

    /// <summary>Text composed: as <see cref="CommitText"/>, but the text put in stays the composing text.</summary>
    public void SetComposingText(string text, int newCursorPosition) => Put(text ?? "", newCursorPosition, composing: true);

    private void Put(string text, int newCursorPosition, bool composing)
    {
        int start, end;
        if (HasComposing)
        {
            (start, end) = (Math.Min(ComposingStart, Editor.Text.Length), Math.Min(ComposingEnd, Editor.Text.Length));
        }
        else
        {
            (start, end) = (SelectionStart, SelectionEnd);
        }
        Run(() =>
        {
            Editor.ReplaceRange(start, end - start, FromInput(text));
            // Where the new text ends: the caret after it (composing may have joined it to the character before).
            int insertedEnd = Editor.Caret;
            int insertedStart = Math.Min(start, insertedEnd);
            if (composing && insertedEnd > insertedStart) (ComposingStart, ComposingEnd) = (insertedStart, insertedEnd);
            else ClearComposing();
            long caret = newCursorPosition > 0 ? (long)insertedEnd + newCursorPosition - 1 : (long)insertedStart + newCursorPosition;
            int target = (int)Math.Clamp(caret, 0, Editor.Text.Length);
            if (target != Editor.Caret || Editor.HasSelection) Editor.MoveTo(Snap(target));
        });
    }

    /// <summary>Marks <paramref name="start"/> to <paramref name="end"/> (either order) as the composing text; an empty region ends composing.</summary>
    public void SetComposingRegion(int start, int end)
    {
        int length = Editor.Text.Length;
        int a = Math.Clamp(Math.Min(start, end), 0, length), b = Math.Clamp(Math.Max(start, end), 0, length);
        if (a == b) ClearComposing();
        else (ComposingStart, ComposingEnd) = (Snap(a), Snap(b));
    }

    /// <summary>The composing text stays as it is, committed.</summary>
    public void FinishComposingText() => ClearComposing();

    /// <summary>Ends composing (the caret moved by a tap, the text changed by other means).</summary>
    public void ClearComposing() => (ComposingStart, ComposingEnd) = (-1, -1);

    /// <summary>Selects <paramref name="start"/> to <paramref name="end"/> (the caret at <paramref name="end"/>).</summary>
    public void SetSelection(int start, int end)
    {
        int length = Editor.Text.Length;
        int anchor = Snap(Math.Clamp(start, 0, length)), caret = Snap(Math.Clamp(end, 0, length));
        Run(() => Editor.Select(anchor, caret));
    }

    /// <summary>
    /// Deletes <paramref name="before"/> characters before the selection and <paramref name="after"/>
    /// after it (UTF-16 units, widened so no surrogate pair is cut); the selection stays on the same text.
    /// </summary>
    public void DeleteSurroundingText(int before, int after)
    {
        string text = Editor.Text;
        int a = SelectionStart, b = SelectionEnd;
        int from = Math.Max(0, a - Math.Max(0, before));
        if (from > 0 && from < text.Length && char.IsLowSurrogate(text[from]) && char.IsHighSurrogate(text[from - 1])) from--;
        int to = (int)Math.Min(text.Length, (long)b + Math.Max(0, after));
        if (to < text.Length && to > 0 && char.IsLowSurrogate(text[to]) && char.IsHighSurrogate(text[to - 1])) to++;
        Delete(from, a, b, to);
    }

    /// <summary>As <see cref="DeleteSurroundingText"/>, counting code points (a surrogate pair is one).</summary>
    public void DeleteSurroundingTextInCodePoints(int before, int after)
    {
        string text = Editor.Text;
        int a = SelectionStart, b = SelectionEnd, from = a, to = b;
        for (int n = 0; n < before && from > 0; n++)
            from -= from > 1 && char.IsLowSurrogate(text[from - 1]) && char.IsHighSurrogate(text[from - 2]) ? 2 : 1;
        for (int n = 0; n < after && to < text.Length; n++)
            to += to + 1 < text.Length && char.IsHighSurrogate(text[to]) && char.IsLowSurrogate(text[to + 1]) ? 2 : 1;
        Delete(from, a, b, to);
    }

    /// <summary>Deletes <paramref name="from"/>..<paramref name="a"/> and <paramref name="b"/>..<paramref name="to"/>, keeping the selection a..b on its text.</summary>
    private void Delete(int from, int a, int b, int to)
    {
        if (from == a && to == b) return;
        bool selection = a != b;
        int anchor = Editor.Anchor <= Editor.Caret ? a : b;
        Run(() =>
        {
            if (to > b)
            {
                Editor.ReplaceRange(b, to - b, "");
                Shift(b, to);
            }
            if (from < a)
            {
                Editor.ReplaceRange(from, a - from, "");
                Shift(from, a);
            }
            if (selection)
            {
                // The deletions collapsed the selection: put it back on the same text.
                int start = from, end = from + (b - a);
                Editor.Select(anchor == a ? start : end, anchor == a ? end : start);
            }
        });
    }

    /// <summary>The composing region after <paramref name="start"/>..<paramref name="end"/> was deleted.</summary>
    private void Shift(int start, int end)
    {
        if (!HasComposing) return;
        int Map(int p) => p <= start ? p : p >= end ? p - (end - start) : start;
        int s = Math.Min(Map(ComposingStart), Editor.Text.Length), e = Math.Min(Map(ComposingEnd), Editor.Text.Length);
        if (e > s) (ComposingStart, ComposingEnd) = (s, e);
        else ClearComposing();
    }

    /// <summary>An offset moved off the middle of a surrogate pair.</summary>
    private int Snap(int index)
    {
        string text = Editor.Text;
        return index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]) ? index - 1 : index;
    }

    private void Run(Action change)
    {
        bool was = InInput;
        InInput = true;
        try
        {
            change();
        }
        finally
        {
            InInput = was;
        }
    }
}
