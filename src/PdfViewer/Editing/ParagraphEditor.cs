using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PdfEngine.Geometry;
using PdfEngine.Vector.Editing;

namespace PdfViewer.Editing;

/// <summary>Plain text in and out of the clipboard (the window's clipboard; tests use their own).</summary>
public interface ITextClipboard
{
    string? GetText();
    void SetText(string text);
}

/// <summary>The keys the editor handles; typed characters come as text (<see cref="ParagraphEditor.Type"/>).</summary>
public enum EditorKey { Left, Right, Up, Down, Home, End, Backspace, Delete, Insert, Enter, Tab, A, B, C, E, I, J, L, R, V, X, Y, Z }

[Flags]
public enum EditorModifiers { None = 0, Shift = 1, Control = 2 }

/// <summary>What an editor change touched: the caret or selection only, or the text, its looks or its alignment too (a new layout is needed).</summary>
[Flags]
public enum ParagraphChange { Selection = 1, Content = 2 }

public enum CaretMove { CharLeft, CharRight, WordLeft, WordRight, LineStart, LineEnd, LineUp, LineDown, TextStart, TextEnd }

/// <summary>Where the caret is drawn, in user space: from <paramref name="Bottom"/> to <paramref name="Top"/>.</summary>
public readonly record struct CaretGeometry(PdfPoint Bottom, PdfPoint Top);

/// <summary>A four-cornered area in user space: along the bottom (<paramref name="A"/> to <paramref name="B"/>), then back along the top (<paramref name="C"/> to <paramref name="D"/>).</summary>
public readonly record struct EditorQuad(PdfPoint A, PdfPoint B, PdfPoint C, PdfPoint D);

/// <summary>A character of the laid-out paragraph: drawn from <paramref name="Origin"/> on its baseline (its left end along the line), along <paramref name="AngleDegrees"/>, in <paramref name="Look"/>.</summary>
public readonly record struct GlyphPlacement(int Index, string Text, PdfPoint Origin, double AngleDegrees, TextLook Look);

/// <summary>
/// A paragraph being edited, without any user interface: its text, the look of every character, the
/// caret and the selection, the look the next typed text takes, typing undo, and the moves and edits
/// of a word processor. Where lines are (Home, End, Up, Down, clicks) comes from the engine's preview
/// of the paragraph (<see cref="SetLayout"/>); without one, lines end at line breaks.
/// </summary>
/// <remarks>
/// Every character keeps the look it was read with (its base) and a change made while editing. Only
/// changes become <see cref="PdfStyledRange"/>s, so an edit that formats nothing writes what a plain
/// text replacement writes. Typed text takes the look of the character before the caret (the first
/// character's, at the start), with the pending format (<see cref="Pending"/>) over it. The text is
/// kept as the engine lays it out: line breaks as '\n', tabs as spaces, composed (NFC).
/// </remarks>
public sealed class ParagraphEditor
{
    private readonly record struct CharFormat(TextLook Base, TextFormat Change)
    {
        public TextLook Look => Base.With(Change);
    }

    private sealed record Snapshot(string Text, CharFormat[] Formats, int Caret, int Anchor, PdfTextAlignment Alignment);

    private enum EditKind { None, Typing, Deleting, Other }

    private const int MaxUndo = 200;

    private readonly string _originalText;
    private readonly PdfTextAlignment _originalAlignment;
    private readonly TextLook _defaultLook;
    private readonly ITextClipboard? _clipboard;
    private string _text;
    private List<CharFormat> _formats;
    private PdfTextPreview? _layout;
    private double? _desiredAlong;
    private readonly List<Snapshot> _undo = new();
    private readonly List<Snapshot> _redo = new();
    private EditKind _lastEdit;
    private int _lastEditCaret = -1;

    /// <param name="text">The paragraph's text as read (<see cref="PdfEditableText.Text"/>).</param>
    /// <param name="runs">Its runs (<see cref="PdfEditableText.Runs"/>); characters no run covers look like <paramref name="defaultLook"/>.</param>
    public ParagraphEditor(string text, IReadOnlyList<PdfTextRun> runs, PdfTextAlignment alignment, TextLook defaultLook, ITextClipboard? clipboard = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(runs);
        _defaultLook = defaultLook;
        _clipboard = clipboard;
        _text = Normalize(text, out int[] map);
        _formats = new List<CharFormat>(_text.Length);
        var looks = new TextLook?[_text.Length];
        foreach (var run in runs)
        {
            var look = TextLook.Of(run);
            for (int i = Math.Max(run.Start, 0); i < Math.Min(run.Start + run.Length, text.Length); i++)
                if (map[i] < looks.Length) looks[map[i]] ??= look;
        }
        for (int k = 0; k < _text.Length; k++) _formats.Add(new CharFormat(looks[k] ?? (k > 0 ? _formats[k - 1].Base : defaultLook), TextFormat.None));
        _originalText = _text;
        _originalAlignment = Alignment = alignment;
    }

    /// <summary>Raised after every change, with what it touched.</summary>
    public event EventHandler<ParagraphChange>? Changed;

    public string Text => _text;
    /// <summary>Where the caret is: before character <see cref="Caret"/> (0 to the text's length).</summary>
    public int Caret { get; private set; }
    /// <summary>The other end of the selection (the caret's position when nothing is selected).</summary>
    public int Anchor { get; private set; }
    public int SelectionStart => Math.Min(Caret, Anchor);
    public int SelectionEnd => Math.Max(Caret, Anchor);
    public int SelectionLength => SelectionEnd - SelectionStart;
    public bool HasSelection => Caret != Anchor;
    public string SelectedText => _text.Substring(SelectionStart, SelectionLength);
    public PdfTextAlignment Alignment { get; private set; }
    /// <summary>The look the next typed text takes over the one it would have (Word's "format with nothing selected").</summary>
    public TextFormat Pending { get; private set; } = TextFormat.None;
    /// <summary>Counts changes of the text, looks and alignment: a layout is for the version it was asked for.</summary>
    public int Version { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>The text differs from the paragraph's (looks and alignment aside).</summary>
    public bool IsTextModified => _text != _originalText;

    /// <summary>The paragraph differs from what the page has: its text, a character's look, or its alignment.</summary>
    public bool IsModified => _text != _originalText || Alignment != _originalAlignment || _formats.Any(f => !f.Change.IsEmpty);

    /// <summary>The latest layout of the paragraph (it may be of an earlier text: see <see cref="HasLayout"/>).</summary>
    public PdfTextPreview? Layout => _layout;

    /// <summary>The layout is of the text as it is now.</summary>
    public bool HasLayout => _layout != null && _layout.Text == _text && _layout.Carets.Count == _text.Length + 1;

    /// <summary>A new layout of the paragraph (the engine's preview of <see cref="ToEdit"/>).</summary>
    public void SetLayout(PdfTextPreview layout)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        Raise(ParagraphChange.Selection);
    }

    /// <summary>How character <paramref name="index"/> looks now.</summary>
    public TextLook LookAt(int index) => _formats[index].Look;

    /// <summary>
    /// The look of the selection (a field is null where its characters differ), or with nothing
    /// selected the look typed text would take: what a formatting bar shows.
    /// </summary>
    public TextFormat CurrentLook()
    {
        if (HasSelection)
        {
            var range = Enumerable.Range(SelectionStart, SelectionLength).ToList();
            var visible = range.Where(i => _text[i] != '\n').ToList();
            return TextFormat.Common((visible.Count > 0 ? visible : range).Select(i => _formats[i].Look));
        }
        return TextFormat.Common(new[] { TypingFormat(Caret).Look });
    }

    // ------------------------------------------------------------------ the edit

    /// <summary>The ranges whose look was changed, as the engine takes them (none when nothing was formatted).</summary>
    public IReadOnlyList<PdfStyledRange> Styles()
    {
        var ranges = new List<PdfStyledRange>();
        for (int i = 0; i < _formats.Count;)
        {
            var change = _formats[i].Change;
            int j = i + 1;
            while (j < _formats.Count && _formats[j].Change == change) j++;
            if (!change.IsEmpty) ranges.Add(new PdfStyledRange(i, j - i, change.ToStyle()));
            i = j;
        }
        return ranges;
    }

    /// <summary>The paragraph's replacement: its text, the ranges given a new look, and its alignment when that changed.</summary>
    public PdfReplaceText ToEdit(int pageNumber, int textId)
    {
        var styles = Styles();
        return new PdfReplaceText(pageNumber, textId, _text)
        {
            Styles = styles.Count > 0 ? styles : null,
            Alignment = Alignment != _originalAlignment ? Alignment : null,
        };
    }

    // ------------------------------------------------------------------ keys

    /// <summary>
    /// A key pressed: moves (Shift extends the selection, Ctrl moves by word, or to the text's start
    /// and end with Home and End), deletes (Ctrl by word), line breaks, the clipboard (Ctrl+C, X, V,
    /// Ctrl+Insert, Shift+Insert, Shift+Delete), Ctrl+A, Ctrl+B, Ctrl+I, the alignments of a word
    /// processor (Ctrl+L, E, R, J), Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z). False for a key the editor
    /// does not handle.
    /// </summary>
    public bool HandleKey(EditorKey key, EditorModifiers modifiers = EditorModifiers.None)
    {
        bool shift = modifiers.HasFlag(EditorModifiers.Shift), ctrl = modifiers.HasFlag(EditorModifiers.Control);
        switch (key)
        {
            case EditorKey.Left: Move(ctrl ? CaretMove.WordLeft : CaretMove.CharLeft, shift); return true;
            case EditorKey.Right: Move(ctrl ? CaretMove.WordRight : CaretMove.CharRight, shift); return true;
            case EditorKey.Up: Move(CaretMove.LineUp, shift); return true;
            case EditorKey.Down: Move(CaretMove.LineDown, shift); return true;
            case EditorKey.Home: Move(ctrl ? CaretMove.TextStart : CaretMove.LineStart, shift); return true;
            case EditorKey.End: Move(ctrl ? CaretMove.TextEnd : CaretMove.LineEnd, shift); return true;
            case EditorKey.Backspace: Backspace(ctrl); return true;
            case EditorKey.Delete:
                if (shift && !ctrl) Cut();
                else Delete(ctrl);
                return true;
            case EditorKey.Insert when ctrl: Copy(); return true;
            case EditorKey.Insert when shift: Paste(); return true;
            case EditorKey.Enter when !ctrl: Type("\n"); return true;
            case EditorKey.Tab when !ctrl: Type("\t"); return true;
        }
        if (!ctrl) return false;
        switch (key)
        {
            case EditorKey.A: SelectAll(); return true;
            case EditorKey.B: ToggleBold(); return true;
            case EditorKey.I: ToggleItalic(); return true;
            case EditorKey.L: SetAlignment(PdfTextAlignment.Left); return true;
            case EditorKey.E: SetAlignment(PdfTextAlignment.Center); return true;
            case EditorKey.R: SetAlignment(PdfTextAlignment.Right); return true;
            case EditorKey.J: SetAlignment(PdfTextAlignment.Justified); return true;
            case EditorKey.C: Copy(); return true;
            case EditorKey.X: Cut(); return true;
            case EditorKey.V: Paste(); return true;
            case EditorKey.Z: if (shift) Redo(); else Undo(); return true;
            case EditorKey.Y: Redo(); return true;
            default: return false;
        }
    }

    // ------------------------------------------------------------------ caret and selection

    /// <summary>Moves the caret; <paramref name="extend"/> keeps the selection's other end where it is.</summary>
    public void Move(CaretMove move, bool extend = false)
    {
        bool vertical = move is CaretMove.LineUp or CaretMove.LineDown;
        if (!vertical) _desiredAlong = null;
        int target = move switch
        {
            CaretMove.CharLeft => !extend && HasSelection ? SelectionStart : PreviousStop(Caret),
            CaretMove.CharRight => !extend && HasSelection ? SelectionEnd : NextStop(Caret),
            CaretMove.WordLeft => WordLeft(Caret),
            CaretMove.WordRight => WordRight(Caret),
            CaretMove.LineStart => LineStart(Caret),
            CaretMove.LineEnd => LineEnd(Caret),
            CaretMove.LineUp => Vertical(-1),
            CaretMove.LineDown => Vertical(1),
            CaretMove.TextStart => 0,
            _ => _text.Length,
        };
        SetCaret(target, extend, keepDesired: vertical);
    }

    /// <summary>Puts the caret at <paramref name="index"/> (a click; with Shift, extending the selection).</summary>
    public void MoveTo(int index, bool extend = false) => SetCaret(index, extend);

    /// <summary>Selects from <paramref name="anchor"/> to <paramref name="caret"/> (a drag).</summary>
    public void Select(int anchor, int caret)
    {
        Anchor = Math.Clamp(anchor, 0, _text.Length);
        SetCaret(caret, extend: true);
    }

    public void SelectAll() => Select(0, _text.Length);

    /// <summary>Selects the word, run of spaces or run of punctuation at <paramref name="index"/> (a double-click).</summary>
    public void SelectWordAt(int index)
    {
        if (_text.Length == 0) return;
        int i = Math.Clamp(index, 0, _text.Length - 1);
        if (_text[i] == '\n' && i > 0 && _text[i - 1] != '\n') i--;
        if (_text[i] == '\n')
        {
            MoveTo(i);
            return;
        }
        int kind = Class(_text[i]), start = i, end = i + 1;
        while (start > 0 && _text[start - 1] != '\n' && Class(_text[start - 1]) == kind) start--;
        while (end < _text.Length && _text[end] != '\n' && Class(_text[end]) == kind) end++;
        Select(start, end);
    }

    private void SetCaret(int index, bool extend, bool keepDesired = false)
    {
        if (!keepDesired) _desiredAlong = null;
        Caret = Math.Clamp(index, 0, _text.Length);
        if (!extend) Anchor = Caret;
        Pending = TextFormat.None;
        _lastEdit = EditKind.None;
        Raise(ParagraphChange.Selection);
    }

    // ------------------------------------------------------------------ editing

    /// <summary>Typed text: replaces the selection, in the look typed text takes. Consecutive typing is one undo step.</summary>
    public void Type(string text)
    {
        string clean = Clean(text);
        if (clean.Length == 0) return;
        Record(EditKind.Typing);
        Replace(SelectionStart, SelectionLength, clean);
        Done(EditKind.Typing);
    }

    /// <summary>Text put in at once (pasted, or set by a screen reader): replaces the selection, one undo step of its own.</summary>
    public void Insert(string text)
    {
        string clean = Clean(text);
        if (clean.Length == 0 && !HasSelection) return;
        Record(EditKind.Other);
        Replace(SelectionStart, SelectionLength, clean);
        Done(EditKind.Other);
    }

    /// <summary>Deletes the selection, or the character (with <paramref name="word"/>, to the word's start) before the caret.</summary>
    public void Backspace(bool word = false)
    {
        if (HasSelection)
        {
            Insert(string.Empty);
            return;
        }
        int from = word ? WordLeft(Caret) : PreviousStop(Caret);
        if (from == Caret) return;
        Record(EditKind.Deleting);
        Replace(from, Caret - from, string.Empty);
        Done(EditKind.Deleting);
    }

    /// <summary>Deletes the selection, or the character (with <paramref name="word"/>, to the next word) after the caret.</summary>
    public void Delete(bool word = false)
    {
        if (HasSelection)
        {
            Insert(string.Empty);
            return;
        }
        int to = word ? WordRight(Caret) : NextStop(Caret);
        if (to == Caret) return;
        Record(EditKind.Deleting);
        Replace(Caret, to - Caret, string.Empty);
        Done(EditKind.Deleting);
    }

    public void Copy()
    {
        if (HasSelection) _clipboard?.SetText(SelectedText.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
    }

    public void Cut()
    {
        if (!HasSelection) return;
        Copy();
        Insert(string.Empty);
    }

    public void Paste()
    {
        if (_clipboard?.GetText() is { Length: > 0 } text) Insert(text);
    }

    // ------------------------------------------------------------------ formatting

    /// <summary>A new look for the selection or, with nothing selected, for the text typed next.</summary>
    public void Format(TextFormat change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.IsEmpty) return;
        if (!HasSelection)
        {
            Pending = Pending.Then(change);
            _lastEdit = EditKind.None;
            Raise(ParagraphChange.Selection);
            return;
        }
        Record(EditKind.Other);
        for (int i = SelectionStart; i < SelectionEnd; i++)
            _formats[i] = _formats[i] with { Change = _formats[i].Change.Then(change).Over(_formats[i].Base) };
        Done(EditKind.Other);
    }

    /// <summary>Bold on, or off when everything it applies to is bold already.</summary>
    public void ToggleBold() => Format(new TextFormat(Bold: CurrentLook().Bold != true));

    /// <summary>Italic on, or off when everything it applies to is italic already.</summary>
    public void ToggleItalic() => Format(new TextFormat(Italic: CurrentLook().Italic != true));

    public void SetAlignment(PdfTextAlignment alignment)
    {
        if (alignment == Alignment) return;
        Record(EditKind.Other);
        Alignment = alignment;
        Done(EditKind.Other);
    }

    // ------------------------------------------------------------------ undo

    public bool Undo() => Step(_undo, _redo);

    public bool Redo() => Step(_redo, _undo);

    private bool Step(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0) return false;
        to.Add(Take());
        var s = from[^1];
        from.RemoveAt(from.Count - 1);
        _text = s.Text;
        _formats = s.Formats.ToList();
        Caret = s.Caret;
        Anchor = s.Anchor;
        Alignment = s.Alignment;
        Pending = TextFormat.None;
        _desiredAlong = null;
        _lastEdit = EditKind.None;
        Version++;
        Raise(ParagraphChange.Content | ParagraphChange.Selection);
        return true;
    }

    private Snapshot Take() => new(_text, _formats.ToArray(), Caret, Anchor, Alignment);

    /// <summary>Keeps the state before an edit for undo, unless the edit goes on the one before it (typing on, deleting on).</summary>
    private void Record(EditKind kind)
    {
        bool goesOn = kind != EditKind.Other && kind == _lastEdit && Caret == _lastEditCaret && !HasSelection;
        if (!goesOn)
        {
            _undo.Add(Take());
            if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        }
        _redo.Clear();
    }

    private void Done(EditKind kind)
    {
        _lastEdit = kind;
        _lastEditCaret = Caret;
        _desiredAlong = null;
        Version++;
        Raise(ParagraphChange.Content | ParagraphChange.Selection);
    }

    /// <summary>Characters <paramref name="start"/> to <paramref name="start"/> + <paramref name="length"/> replaced by <paramref name="insert"/>, which takes the typing look there; the caret after it.</summary>
    private void Replace(int start, int length, string insert)
    {
        var typed = TypingFormat(start);
        _text = string.Concat(_text.AsSpan(0, start), insert, _text.AsSpan(start + length));
        _formats.RemoveRange(start, length);
        _formats.InsertRange(start, Enumerable.Repeat(typed, insert.Length));
        Caret = Anchor = start + insert.Length;
        Pending = TextFormat.None;
        Recompose();
    }

    /// <summary>
    /// The look of text typed at <paramref name="at"/>: the character's before it (at the start, the
    /// first character's, as the engine gives it), with the pending format over it.
    /// </summary>
    private CharFormat TypingFormat(int at)
    {
        var source = at > 0 ? _formats[at - 1]
            : _formats.Count > 0 ? _formats[0]
            : new CharFormat(_defaultLook, TextFormat.None);
        return source with { Change = source.Change.Then(Pending).Over(source.Base) };
    }

    /// <summary>Composes characters typed apart (a letter, then its accent) as the engine lays them out.</summary>
    private void Recompose()
    {
        try
        {
            if (_text.IsNormalized(NormalizationForm.FormC)) return;
        }
        catch (ArgumentException)
        {
            return; // a lone surrogate: left as it is
        }
        string composed = Normalize(_text, out int[] map);
        var formats = new CharFormat?[composed.Length];
        for (int i = 0; i < _text.Length; i++)
            if (map[i] < formats.Length) formats[map[i]] ??= _formats[i];
        var list = new List<CharFormat>(composed.Length);
        for (int k = 0; k < composed.Length; k++) list.Add(formats[k] ?? (k > 0 ? list[k - 1] : _formats[0]));
        Caret = map[Caret];
        Anchor = map[Anchor];
        _text = composed;
        _formats = list;
    }

    /// <summary>Line breaks as '\n', tabs as spaces, other control characters dropped.</summary>
    private static string Clean(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                sb.Append('\n');
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            else if (c == '\t') sb.Append(' ');
            else if (c == '\n' || (c >= ' ' && c != '\u007F')) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The text as the engine lays it out (each text element composed on its own), with where each offset went.</summary>
    internal static string Normalize(string text, out int[] map)
    {
        map = new int[text.Length + 1];
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(text, i);
            string element = text.Substring(i, length);
            for (int k = 0; k < length; k++) map[i + k] = sb.Length;
            string laid;
            try
            {
                laid = element is "\r\n" or "\r" ? "\n" : element == "\t" ? " " : element.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                laid = element;
            }
            sb.Append(laid);
            i += length;
        }
        map[text.Length] = sb.Length;
        return sb.ToString();
    }

    private void Raise(ParagraphChange change) => Changed?.Invoke(this, change);

    // ------------------------------------------------------------------ where things are

    private int NextStop(int i) => i >= _text.Length ? _text.Length : i + StringInfo.GetNextTextElementLength(_text, i);

    private int PreviousStop(int i)
    {
        if (i <= 0) return 0;
        if (_text[i - 1] == '\n') return i - 1;
        int p = _text.LastIndexOf('\n', i - 1) + 1, last = p;
        while (p < i)
        {
            last = p;
            p += StringInfo.GetNextTextElementLength(_text, p);
        }
        return last;
    }

    /// <summary>0: a space; 1: a letter, digit or mark (part of a word); 2: punctuation and symbols.</summary>
    private static int Class(char c) =>
        char.IsWhiteSpace(c) ? 0
        : char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c)
          || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark ? 1
        : 2;

    /// <summary>The start of the next word (past this one and the spaces after it); a line break is a stop of its own.</summary>
    private int WordRight(int i)
    {
        int n = _text.Length;
        if (i >= n) return n;
        if (_text[i] == '\n') return i + 1;
        int kind = Class(_text[i]);
        if (kind != 0) while (i < n && _text[i] != '\n' && Class(_text[i]) == kind) i++;
        while (i < n && _text[i] != '\n' && Class(_text[i]) == 0) i++;
        return i;
    }

    /// <summary>The start of this word, or of the one before when the caret is at a word's start.</summary>
    private int WordLeft(int i)
    {
        if (i <= 0) return 0;
        if (_text[i - 1] == '\n') return i - 1;
        while (i > 0 && _text[i - 1] != '\n' && Class(_text[i - 1]) == 0) i--;
        if (i > 0 && _text[i - 1] != '\n')
        {
            int kind = Class(_text[i - 1]);
            while (i > 0 && _text[i - 1] != '\n' && Class(_text[i - 1]) == kind) i--;
        }
        return i;
    }

    private int LineOf(int index) => HasLayout ? _layout!.Carets[index].Line : _text.Take(index).Count(c => c == '\n');

    private PdfPreviewLine? LayoutLine(int line) => HasLayout && line >= 0 && line < _layout!.Lines.Count ? _layout.Lines[line] : null;

    private int LineStart(int index) =>
        LayoutLine(LineOf(index)) is { } line ? line.Start : index == 0 ? 0 : _text.LastIndexOf('\n', index - 1) + 1;

    private int LineEnd(int index)
    {
        if (LayoutLine(LineOf(index)) is { } line) return line.Start + line.Length;
        int end = _text.IndexOf('\n', index);
        return end < 0 ? _text.Length : end;
    }

    /// <summary>The caret's position on the line above (-1) or below (1), as near along the lines as where vertical moves began.</summary>
    private int Vertical(int direction)
    {
        if (!HasLayout)
        {
            int start = LineStart(Caret), column = Caret - start;
            if (direction < 0)
            {
                if (start == 0) return 0;
                int above = LineStart(start - 1);
                return Math.Min(above + column, start - 1);
            }
            int end = LineEnd(Caret);
            if (end >= _text.Length) return _text.Length;
            return Math.Min(end + 1 + column, LineEnd(end + 1));
        }
        var stops = _layout!.Carets;
        int target = stops[Caret].Line + direction;
        if (target < 0) return 0;
        if (target > stops[^1].Line) return _text.Length;
        var u = Along(stops[Caret]);
        double want = _desiredAlong ??= Dot(stops[Caret].Baseline, u);
        int best = -1;
        double bestDistance = double.MaxValue;
        foreach (var stop in stops)
        {
            if (stop.Line != target) continue;
            double d = Math.Abs(Dot(stop.Baseline, u) - want);
            if (d < bestDistance - 1e-9)
            {
                best = stop.Index;
                bestDistance = d;
            }
        }
        return best < 0 ? Caret : best;
    }

    /// <summary>The caret position nearest a point in user space: on the line the point is in (or nearest), at the nearest stop along it.</summary>
    public int HitTest(PdfPoint point)
    {
        if (!HasLayout) return Caret;
        var stops = _layout!.Carets;
        int bestLine = stops[0].Line;
        double bestDistance = double.MaxValue;
        foreach (var first in stops.GroupBy(s => s.Line).Select(g => g.First()))
        {
            var up = Unit(Sub(first.Top, first.Bottom));
            double ascent = Length(Sub(first.Top, first.Baseline)), descent = Length(Sub(first.Bottom, first.Baseline));
            if (LayoutLine(first.Line) is { } line)
            {
                ascent = Math.Max(ascent, line.Ascent);
                descent = Math.Max(descent, line.Descent);
            }
            double across = Dot(Sub(point, first.Baseline), up);
            double distance = across > ascent ? across - ascent : across < -descent ? -descent - across : 0;
            if (distance < bestDistance - 1e-9)
            {
                bestDistance = distance;
                bestLine = first.Line;
            }
        }
        int best = Caret;
        double bestAlong = double.MaxValue;
        foreach (var stop in stops)
        {
            if (stop.Line != bestLine) continue;
            double d = Math.Abs(Dot(Sub(point, stop.Baseline), Along(stop)));
            if (d < bestAlong - 1e-9)
            {
                bestAlong = d;
                best = stop.Index;
            }
        }
        return best;
    }

    /// <summary>The caret's line, in user space (null until there is a layout of the text).</summary>
    public CaretGeometry? CaretLine() => HasLayout ? new CaretGeometry(_layout!.Carets[Caret].Bottom, _layout.Carets[Caret].Top) : null;

    /// <summary>The selection as one area per line, in user space, from each line's lowest to its highest reach.</summary>
    public IReadOnlyList<EditorQuad> SelectionAreas()
    {
        if (!HasSelection || !HasLayout) return Array.Empty<EditorQuad>();
        var stops = _layout!.Carets;
        var spans = new SortedDictionary<int, (PdfCaretStop First, double Min, double Max)>();
        for (int i = SelectionStart; i < SelectionEnd; i++)
        {
            var (a, u) = (stops[i], Along(stops[i]));
            double p0 = Dot(a.Baseline, u), p1;
            if (stops[i + 1].Line == a.Line) p1 = Dot(stops[i + 1].Baseline, u);
            else
            {
                // The last character of its line: to the line's end; a space or line break a little past it.
                p1 = LayoutLine(a.Line) is { } line ? Math.Max(p0, Dot(line.BaselineEnd, u)) : p0;
                if (char.IsWhiteSpace(_text[i]) && p1 - p0 < 1e-6) p1 = p0 + 0.25 * Length(Sub(a.Top, a.Bottom));
            }
            var (lo, hi) = (Math.Min(p0, p1), Math.Max(p0, p1));
            spans[a.Line] = spans.TryGetValue(a.Line, out var s) ? (s.First, Math.Min(s.Min, lo), Math.Max(s.Max, hi)) : (a, lo, hi);
        }
        var areas = new List<EditorQuad>(spans.Count);
        foreach (var (lineIndex, (stop, min, max)) in spans)
        {
            var u = Along(stop);
            var n = Unit(Sub(stop.Top, stop.Bottom));
            double ascent = Length(Sub(stop.Top, stop.Baseline)), descent = Length(Sub(stop.Bottom, stop.Baseline));
            if (LayoutLine(lineIndex) is { } line)
            {
                ascent = Math.Max(ascent, line.Ascent);
                descent = Math.Max(descent, line.Descent);
            }
            double origin = Dot(stop.Baseline, u);
            PdfPoint At(double along, double across) => new(
                stop.Baseline.X + (along - origin) * u.X + across * n.X, stop.Baseline.Y + (along - origin) * u.Y + across * n.Y);
            areas.Add(new EditorQuad(At(min, -descent), At(max, -descent), At(max, ascent), At(min, ascent)));
        }
        return areas;
    }

    /// <summary>Where each character of the laid-out text is drawn (line breaks and spaces have nothing to draw).</summary>
    public IReadOnlyList<GlyphPlacement> Glyphs()
    {
        if (!HasLayout) return Array.Empty<GlyphPlacement>();
        var stops = _layout!.Carets;
        var glyphs = new List<GlyphPlacement>(_text.Length);
        for (int i = 0; i < _text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(_text, i);
            string element = _text.Substring(i, length);
            if (!string.IsNullOrWhiteSpace(element))
            {
                var (a, next) = (stops[i], stops[i + length]);
                var u = Along(a);
                // Right to left, the character's stop is its right end: it starts at the next one.
                var origin = next.Line == a.Line && Dot(Sub(next.Baseline, a.Baseline), u) < 0 ? next.Baseline : a.Baseline;
                glyphs.Add(new GlyphPlacement(i, element, origin, Math.Atan2(u.Y, u.X) * 180 / Math.PI, LookAt(i)));
            }
            i += length;
        }
        return glyphs;
    }

    /// <summary>The direction along a stop's line: its caret (bottom to top) turned a quarter clockwise.</summary>
    private static PdfPoint Along(PdfCaretStop stop)
    {
        var up = Unit(Sub(stop.Top, stop.Bottom));
        return up == default ? new PdfPoint(1, 0) : new PdfPoint(up.Y, -up.X);
    }

    private static PdfPoint Sub(PdfPoint a, PdfPoint b) => new(a.X - b.X, a.Y - b.Y);
    private static double Dot(PdfPoint a, PdfPoint b) => a.X * b.X + a.Y * b.Y;
    private static double Length(PdfPoint a) => Math.Sqrt(a.X * a.X + a.Y * a.Y);

    private static PdfPoint Unit(PdfPoint a)
    {
        double length = Length(a);
        return length < 1e-9 ? default : new PdfPoint(a.X / length, a.Y / length);
    }
}
