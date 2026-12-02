using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.Accessibility;
using Android.Views.InputMethods;
using PdfViewer.Editing;
using PdfViewer.Web.Engine;
using Color = Android.Graphics.Color;
using Path = Android.Graphics.Path;

namespace PdfViewer.Android;

/// <summary>
/// A paragraph edited on the page: the caret and the selection where the engine's layout puts them,
/// the characters drawn there while the page's own drawing of the edit (<see cref="SetLive"/>) is
/// made, the text being composed underlined, the area the edit covers and the paragraphs and
/// pictures it now reaches over. The system keyboard types through an input connection
/// (<see cref="ParagraphInputConnection"/>); a hardware keyboard's keys and shortcuts come as key
/// events. A tap places the caret (and a handle to drag it), a double tap or a long press selects a
/// word with a handle at each end, and a floating menu has Cut, Copy, Paste and Select all. TalkBack
/// reads the view as an editable text, its caret moves and text changes announced.
/// </summary>
internal sealed partial class ContentEditView
{
    private enum HandleKind { None, Caret, Start, End }

    private ViewerTextEdit? _edit;
    private TextInputBridge? _bridge;
    private ParagraphInputConnection? _connection;
    private IEditable? _mirror;
    private Java.Lang.Object? _composingSpan;

    private Bitmap? _live;
    private RectF _liveShown = new();
    private int _liveVersion = -1;

    private bool _caretOn = true;
    private Java.Lang.IRunnable? _blink;

    private HandleKind _handleDrag;
    private float _handleOffsetX, _handleOffsetY;
    private bool _caretHandle, _selectionHandles, _doubleTapped;
    private ActionMode? _actions;

    // What the input method was last told (or what TalkBack last heard).
    private string _knownText = "";
    private int _knownStart, _knownEnd;
    private bool _keying, _restartPosted;
    private int _deadChar;

    private readonly Paint _caretPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _selectionPaint = new();
    private readonly Paint _composingPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _overlapPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _editOutline = new(PaintFlags.AntiAlias);
    private readonly Paint _paper = new();
    private readonly Paint _glyphPaint = new(PaintFlags.AntiAlias | PaintFlags.SubpixelText);
    private readonly Dictionary<(int Kind, TypefaceStyle Style), Typeface?> _typefaces = new();

    private void InitText(Color accent)
    {
        _caretPaint.Color = accent;
        _caretPaint.StrokeWidth = 2 * _density;
        _caretPaint.StrokeCap = Paint.Cap.Round;
        _selectionPaint.Color = Color.Argb(80, accent.R, accent.G, accent.B);
        _composingPaint.Color = Color.Argb(220, 40, 40, 40);
        _composingPaint.StrokeWidth = 1.5f * _density;
        _overlapPaint.SetStyle(Paint.Style.Stroke);
        _overlapPaint.StrokeWidth = 2 * _density;
        _overlapPaint.Color = Color.Rgb(0xD3, 0x2F, 0x2F);
        _overlapPaint.SetPathEffect(new DashPathEffect([5 * _density, 3 * _density], 0));
        _editOutline.SetStyle(Paint.Style.Stroke);
        _editOutline.StrokeWidth = 1.5f * _density;
        _editOutline.Color = accent;
        _paper.Color = Color.White;
    }

    /// <summary>The paragraph being edited (null when none).</summary>
    public ViewerTextEdit? TextEdit => _edit;

    /// <summary>While the edit is written: taps, keys and the keyboard's input are ignored.</summary>
    public bool InputBlocked { get; set; }

    /// <summary>Escape, or the keyboard's Done: the edit should end.</summary>
    public event System.Action? DoneRequested;

    /// <summary>The caret, the selection or the text changed (for the formatting bar).</summary>
    public event System.Action? TextStateChanged;

    /// <summary>Starts editing a paragraph on the page, the keyboard shown.</summary>
    public void BeginText(ViewerTextEdit edit)
    {
        EndText();
        Current = null;
        CancelDrag();
        _edit = edit;
        _bridge = new TextInputBridge(edit.Editor);
        _edit.Changed += OnEditDrawn;
        _edit.Editor.Changed += OnEditorChanged;
        _knownText = _edit.Editor.Text;
        (_knownStart, _knownEnd) = (_edit.Editor.SelectionStart, _edit.Editor.SelectionEnd);
        _spokenText = _bridge.Text;
        (_spokenStart, _spokenEnd) = (_knownStart, _knownEnd);
        _caretHandle = false;
        _selectionHandles = false;
        _caretOn = true;
        InputBlocked = false;
        RequestFocus();
        Keyboard()?.RestartInput(this);
        ShowKeyboard();
        StartBlink();
        SendAccessibilityEvent(EventTypes.ViewFocused);
        Invalidate();
    }

    /// <summary>Stops editing (the edit was written or dropped): the keyboard goes.</summary>
    public void EndText()
    {
        if (_edit == null) return;
        HideActions();
        _edit.Changed -= OnEditDrawn;
        _edit.Editor.Changed -= OnEditorChanged;
        _edit = null;
        _bridge = null;
        _connection = null;
        _mirror = null;
        SetLive(null, new RectF(), -1);
        StopBlink();
        _handleDrag = HandleKind.None;
        var keyboard = Keyboard();
        keyboard?.HideSoftInputFromWindow(WindowToken, HideSoftInputFlags.None);
        keyboard?.RestartInput(this);
        Invalidate();
    }

    /// <summary>The page's drawing of the edited area for the edit as it was at <paramref name="version"/> (null drops it). The old one is recycled.</summary>
    public void SetLive(Bitmap? live, RectF shown, int version)
    {
        var old = _live;
        _live = live;
        _liveShown = shown;
        _liveVersion = version;
        if (old != null && !ReferenceEquals(old, live)) old.Recycle();
        Invalidate();
    }

    /// <summary>Input is taken again after a write that failed: the keyboard starts over on the edit as it is.</summary>
    public void ResumeInput()
    {
        if (_edit == null) return;
        InputBlocked = false;
        _bridge?.ClearComposing();
        _knownText = _edit.Editor.Text;
        (_knownStart, _knownEnd) = (_edit.Editor.SelectionStart, _edit.Editor.SelectionEnd);
        RequestFocus();
        Keyboard()?.RestartInput(this);
        ShowKeyboard();
        Invalidate();
    }

    public void ShowKeyboard()
    {
        if (_edit == null) return;
        RequestFocus();
        Keyboard()?.ShowSoftInput(this, ShowFlags.Implicit);
    }

    private InputMethodManager? Keyboard() => Context?.GetSystemService(Context.InputMethodService)?.JavaCast<InputMethodManager>();

    // ------------------------------------------------------------------ the editor's changes

    private void OnEditDrawn()
    {
        Invalidate();
        if (_actions != null) _actions.InvalidateContentRect();
    }

    private void OnEditorChanged(object? sender, ParagraphChange change)
    {
        if (_edit == null || _bridge == null) return;
        var editor = _edit.Editor;
        _caretOn = true;
        if (change.HasFlag(ParagraphChange.Content)) Post(() => KeepCaretInView());
        // Within a keyboard batch (a layout can land between its calls) the keyboard hears of it at the batch's end.
        if (!_bridge.InInput && _connection?.InBatch != true)
        {
            bool textChanged = editor.Text != _knownText;
            bool selectionChanged = editor.SelectionStart != _knownStart || editor.SelectionEnd != _knownEnd;
            if (_keying)
            {
                // A key typed it: the keyboard hears of it as of a change it made.
                _bridge.ClearComposing();
                ReportSelection();
            }
            else if (textChanged)
            {
                // Undo, a join, the formatting bar, a paste from the menu: the keyboard starts over.
                _bridge.ClearComposing();
                RestartInputSoon();
            }
            else if (selectionChanged)
            {
                _bridge.ClearComposing();
                ReportSelection();
            }
        }
        Announce();
        TextStateChanged?.Invoke();
        Invalidate();
    }

    /// <summary>An input method's call (or batch of calls) is done: it is told where the selection and the composing text are.</summary>
    internal void InputDone()
    {
        if (_edit == null) return;
        ReportSelection();
        Invalidate();
    }

    private void ReportSelection()
    {
        if (_edit == null || _bridge == null) return;
        var editor = _edit.Editor;
        _knownText = editor.Text;
        (_knownStart, _knownEnd) = (editor.SelectionStart, editor.SelectionEnd);
        if (_connection?.InBatch == true) return; // at the batch's end
        Keyboard()?.UpdateSelection(this, editor.SelectionStart, editor.SelectionEnd,
            _bridge.HasComposing ? _bridge.ComposingStart : -1, _bridge.HasComposing ? _bridge.ComposingEnd : -1);
    }

    private void RestartInputSoon()
    {
        if (_edit != null)
        {
            _knownText = _edit.Editor.Text;
            (_knownStart, _knownEnd) = (_edit.Editor.SelectionStart, _edit.Editor.SelectionEnd);
        }
        if (_restartPosted) return;
        _restartPosted = true;
        Post(() =>
        {
            _restartPosted = false;
            if (_edit != null) Keyboard()?.RestartInput(this);
        });
    }

    /// <summary>The text as the input connection's editable (the base class reads it for what it is not told by the bridge).</summary>
    internal IEditable Mirror()
    {
        _mirror ??= new SpannableStringBuilder();
        if (_bridge == null) return _mirror;
        string text = _bridge.Text;
        if (_mirror.ToString() != text) _mirror.Replace(0, _mirror.Length(), text);
        Selection.SetSelection(_mirror, _bridge.SelectionStart, _bridge.SelectionEnd);
        BaseInputConnection.RemoveComposingSpans(_mirror);
        if (_bridge.HasComposing)
        {
            _composingSpan ??= new global::Android.Text.Style.UnderlineSpan();
            _mirror.SetSpan(_composingSpan, _bridge.ComposingStart, _bridge.ComposingEnd, SpanTypes.ExclusiveExclusive | SpanTypes.Composing);
        }
        return _mirror;
    }

    /// <summary>Whether the input method's calls are taken now.</summary>
    internal bool AcceptsInput(TextInputBridge bridge) => ReferenceEquals(bridge, _bridge) && !InputBlocked;

    internal void InputChanged()
    {
        _caretHandle = false;
        _selectionHandles = false;
        HideActions();
    }

    // ------------------------------------------------------------------ the keyboard

    public override bool OnCheckIsTextEditor() => _edit != null;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
    {
        if (_edit == null || _bridge == null || outAttrs == null) return base.OnCreateInputConnection(outAttrs);
        outAttrs.InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect;
        // Enter types a new paragraph (no Done key in its place); no full-screen editor in landscape.
        outAttrs.ImeOptions = ImeFlags.NoExtractUi | ImeFlags.NoEnterAction | (ImeFlags)ImeAction.None;
        outAttrs.InitialSelStart = _bridge.SelectionStart;
        outAttrs.InitialSelEnd = _bridge.SelectionEnd;
        outAttrs.InitialCapsMode = TextUtils.GetCapsMode(_bridge.Text, _bridge.SelectionStart, (CapitalizationMode)outAttrs.InputType);
        outAttrs.HintText = new Java.Lang.String("Paragraph text");
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) outAttrs.SetInitialSurroundingText(new Java.Lang.String(_bridge.Text));
        _knownText = _edit.Editor.Text;
        (_knownStart, _knownEnd) = (_bridge.SelectionStart, _bridge.SelectionEnd);
        _mirror = null;
        _connection = new ParagraphInputConnection(this, _bridge);
        return _connection;
    }

    public override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? e)
    {
        if (_edit == null || e == null) return base.OnKeyDown(keyCode, e);
        if (InputBlocked) return true;
        if (keyCode == Keycode.Escape)
        {
            DoneRequested?.Invoke();
            return true;
        }
        var editor = _edit.Editor;
        var modifiers = (e.IsShiftPressed ? EditorModifiers.Shift : EditorModifiers.None) | (e.IsCtrlPressed ? EditorModifiers.Control : EditorModifiers.None);
        EditorKey? key = keyCode switch
        {
            Keycode.DpadLeft => EditorKey.Left,
            Keycode.DpadRight => EditorKey.Right,
            Keycode.DpadUp => EditorKey.Up,
            Keycode.DpadDown => EditorKey.Down,
            Keycode.MoveHome => EditorKey.Home,
            Keycode.MoveEnd => EditorKey.End,
            Keycode.Del => EditorKey.Backspace,
            Keycode.ForwardDel => EditorKey.Delete,
            Keycode.Insert => EditorKey.Insert,
            Keycode.Enter or Keycode.NumpadEnter => EditorKey.Enter,
            Keycode.A => EditorKey.A,
            Keycode.B => EditorKey.B,
            Keycode.C => EditorKey.C,
            Keycode.E => EditorKey.E,
            Keycode.I => EditorKey.I,
            Keycode.J => EditorKey.J,
            Keycode.L => EditorKey.L,
            Keycode.R => EditorKey.R,
            Keycode.V => EditorKey.V,
            Keycode.X => EditorKey.X,
            Keycode.Y => EditorKey.Y,
            Keycode.Z => EditorKey.Z,
            _ => null,
        };
        bool handled = false;
        _keying = true;
        try
        {
            if (key is { } k && (modifiers.HasFlag(EditorModifiers.Control) || k is not (>= EditorKey.A and <= EditorKey.Z)))
            {
                // A line break with Shift+Enter (a hardware keyboard), a new paragraph with Enter.
                handled = editor.HandleKey(k, k == EditorKey.Enter && !e.IsShiftPressed ? modifiers & ~EditorModifiers.Shift : modifiers);
            }
            if (!handled && !e.IsCtrlPressed && !e.IsAltPressed && !e.IsMetaPressed)
            {
                int c = e.UnicodeChar;
                if ((c & KeyCharacterMap.CombiningAccent) != 0)
                {
                    _deadChar = c & KeyCharacterMap.CombiningAccentMask;
                    handled = true;
                }
                else if (c != 0)
                {
                    if (_deadChar != 0)
                    {
                        int composed = KeyCharacterMap.GetDeadChar(_deadChar, c);
                        _deadChar = 0;
                        if (composed != 0) c = composed;
                    }
                    if (!char.IsControl((char)c) || c > 0xFFFF)
                    {
                        editor.Type(char.ConvertFromUtf32(c));
                        handled = true;
                    }
                }
            }
        }
        finally
        {
            _keying = false;
        }
        if (!handled) return base.OnKeyDown(keyCode, e);
        _caretHandle = false;
        _selectionHandles = false;
        HideActions();
        KeepCaretInView();
        return true;
    }

    // ------------------------------------------------------------------ taps, handles and the menu

    /// <summary>The edit's area on the view (pixels), widened by a finger's reach.</summary>
    private RectF EditArea((float Scale, float Left, float Top) f)
    {
        var b = _edit!.EditBounds;
        var r = ToView(new RectF((float)b.X, (float)b.Y, (float)(b.X + b.Width), (float)(b.Y + b.Height)), f);
        r.Inset(-12 * _density, -12 * _density);
        return r;
    }

    private bool TextTouch(MotionEvent e)
    {
        float x = e.GetX(), y = e.GetY();
        if (e.ActionMasked == MotionEventActions.Down)
        {
            _doubleTapped = false;
            _longPressed = false;
        }
        _gestures.OnTouchEvent(e);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _downX = _lastX = x;
                _downY = _lastY = y;
                _dragging = false;
                _drag = DragKind.Pan;
                float ax = 0, ay = 0;
                _handleDrag = InputBlocked ? HandleKind.None : HandleAt(x, y, out ax, out ay);
                if (_handleDrag != HandleKind.None)
                {
                    _handleOffsetX = x - ax;
                    _handleOffsetY = y - ay;
                    HideActions();
                }
                Parent?.RequestDisallowInterceptTouchEvent(true);
                return true;
            case MotionEventActions.Move:
                if (_handleDrag != HandleKind.None)
                {
                    DragHandle(x, y);
                    return true;
                }
                if (!_dragging && Math.Abs(x - _downX) + Math.Abs(y - _downY) > _touchSlop)
                {
                    _dragging = true;
                    HideActions();
                }
                if (_dragging) PanBy(x - _lastX, y - _lastY);
                _lastX = x;
                _lastY = y;
                return true;
            case MotionEventActions.Up:
            {
                if (_handleDrag != HandleKind.None)
                {
                    _handleDrag = HandleKind.None;
                    if (_edit?.Editor.HasSelection == true) ShowActions();
                    Invalidate();
                    return true;
                }
                bool dragged = _dragging;
                CancelDrag();
                if (dragged)
                {
                    PostSettled();
                    return true;
                }
                if (!_longPressed && !_doubleTapped && Math.Abs(x - _downX) + Math.Abs(y - _downY) <= _touchSlop * 2) TextTap(x, y);
                return true;
            }
            case MotionEventActions.Cancel:
                CancelDrag();
                Invalidate();
                return true;
        }
        return true;
    }

    /// <summary>A tap while editing: on the paragraph it places the caret (on the caret, the menu); elsewhere it ends the edit (<see cref="Tapped"/>).</summary>
    private void TextTap(float x, float y)
    {
        if (_edit == null || InputBlocked) return;
        var f = Fit();
        var point = ToShown(x, y, f);
        if (!EditArea(f).Contains(x, y))
        {
            Tapped?.Invoke(HitTest(x, y, false), point);
            return;
        }
        var editor = _edit.Editor;
        int index = _edit.HitTest(point.X, point.Y);
        bool onCaret = !editor.HasSelection && index == editor.Caret && _caretHandle;
        editor.MoveTo(index);
        _caretHandle = true;
        _selectionHandles = false;
        if (onCaret && _actions == null) ShowActions();
        else HideActions();
        ShowKeyboard();
        PerformClick();
        Invalidate();
    }

    /// <summary>A double tap on the paragraph selects the word there.</summary>
    private bool TextDoubleTap(float x, float y)
    {
        if (_edit == null || InputBlocked) return false;
        var f = Fit();
        if (!EditArea(f).Contains(x, y)) return false;
        _doubleTapped = true;
        SelectWord(x, y, f);
        return true;
    }

    /// <summary>A long press on the paragraph selects the word there; false when it is elsewhere.</summary>
    private bool TextLongPress(float x, float y)
    {
        if (_edit == null || InputBlocked) return false;
        var f = Fit();
        if (!EditArea(f).Contains(x, y)) return false;
        _longPressed = true;
        CancelDrag();
        PerformHapticFeedback(FeedbackConstants.LongPress);
        SelectWord(x, y, f);
        return true;
    }

    /// <summary>Selects the word at a point of the view (after a long press on another paragraph too), its handles and the menu shown.</summary>
    public void SelectWordAt(PointF shown)
    {
        if (_edit == null) return;
        _edit.Editor.SelectWordAt(_edit.HitTest(shown.X, shown.Y));
        _selectionHandles = _edit.Editor.HasSelection;
        _caretHandle = !_selectionHandles;
        if (_selectionHandles) ShowActions();
        Invalidate();
    }

    private void SelectWord(float x, float y, (float Scale, float Left, float Top) f)
    {
        var point = ToShown(x, y, f);
        SelectWordAt(point);
    }

    /// <summary>The caret at <paramref name="index"/> on the view: its bottom, and the direction from its top to its bottom (a unit).</summary>
    private (PointF Bottom, PointF Down, float Length)? CaretOnView(int index, (float Scale, float Left, float Top) f)
    {
        if (_edit?.CaretAt(index) is not { } c) return null;
        var b = ToView(c.X1, c.Y1, f);
        var t = ToView(c.X2, c.Y2, f);
        float dx = b.X - t.X, dy = b.Y - t.Y, length = MathF.Sqrt(dx * dx + dy * dy);
        return length < 0.01f ? (b, new PointF(0, 1), 0) : (b, new PointF(dx / length, dy / length), length);
    }

    private float HandleRadius => 11 * _density;

    /// <summary>The handles shown now, each with the caret bottom it hangs from and its centre.</summary>
    private IEnumerable<(HandleKind Kind, PointF Anchor, PointF Centre, PointF Down)> Handles((float Scale, float Left, float Top) f)
    {
        if (_edit == null || InputBlocked) yield break;
        var editor = _edit.Editor;
        float r = HandleRadius;
        if (editor.HasSelection && _selectionHandles)
        {
            foreach (var (kind, index) in new[] { (HandleKind.Start, editor.SelectionStart), (HandleKind.End, editor.SelectionEnd) })
            {
                if (CaretOnView(index, f) is not { } c) continue;
                var along = new PointF(c.Down.Y, -c.Down.X);
                float side = kind == HandleKind.Start ? -1 : 1;
                yield return (kind, c.Bottom, new PointF(c.Bottom.X + c.Down.X * r + along.X * r * side, c.Bottom.Y + c.Down.Y * r + along.Y * r * side), c.Down);
            }
        }
        else if (!editor.HasSelection && _caretHandle && CaretOnView(editor.Caret, f) is { } c)
        {
            yield return (HandleKind.Caret, c.Bottom, new PointF(c.Bottom.X + c.Down.X * r * 1.6f, c.Bottom.Y + c.Down.Y * r * 1.6f), c.Down);
        }
    }

    private HandleKind HandleAt(float x, float y, out float anchorX, out float anchorY)
    {
        anchorX = anchorY = 0;
        float reach = 24 * _density, best = float.MaxValue;
        var found = HandleKind.None;
        foreach (var h in Handles(Fit()))
        {
            float d = MathF.Sqrt((x - h.Centre.X) * (x - h.Centre.X) + (y - h.Centre.Y) * (y - h.Centre.Y));
            if (d <= reach && d < best)
            {
                best = d;
                found = h.Kind;
                anchorX = h.Anchor.X;
                anchorY = h.Anchor.Y;
            }
        }
        return found;
    }

    /// <summary>
    /// A handle dragged: the caret bottom it hangs from follows the finger (as far from it as when the
    /// drag began), and the caret position is the one nearest the middle of the line there.
    /// </summary>
    private void DragHandle(float x, float y)
    {
        if (_edit == null) return;
        var editor = _edit.Editor;
        var f = Fit();
        int moving = _handleDrag switch
        {
            HandleKind.Start => editor.SelectionStart,
            HandleKind.End => editor.SelectionEnd,
            _ => editor.Caret,
        };
        if (CaretOnView(moving, f) is not { } c) return;
        // Up the line by half its height, so the hit is on the line and not under it.
        float px = x - _handleOffsetX - c.Down.X * c.Length / 2, py = y - _handleOffsetY - c.Down.Y * c.Length / 2;
        var shown = ToShown(px, py, f);
        int index = _edit.HitTest(shown.X, shown.Y);
        switch (_handleDrag)
        {
            case HandleKind.Caret:
                if (index != editor.Caret) editor.MoveTo(index);
                break;
            case HandleKind.Start or HandleKind.End:
            {
                int other = _handleDrag == HandleKind.Start ? editor.SelectionEnd : editor.SelectionStart;
                if (index == other) break; // a selection keeps a character
                editor.Select(other, index);
                _handleDrag = index < other ? HandleKind.Start : HandleKind.End;
                break;
            }
        }
        Invalidate();
    }

    /// <summary>The floating menu (Cut, Copy, Paste, Select all) over the selection or the caret.</summary>
    private void ShowActions()
    {
        if (_edit == null || InputBlocked) return;
        if (_actions != null)
        {
            _actions.Invalidate();
            _actions.InvalidateContentRect();
            return;
        }
        _actions = StartActionMode(new SelectionActions(this), ActionModeType.Floating);
    }

    private void HideActions()
    {
        var actions = _actions;
        _actions = null;
        actions?.Finish();
    }

    /// <summary>The selection's (or the caret's) box on the view, for the floating menu.</summary>
    private Rect ActionsRect()
    {
        var f = Fit();
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        void Add(PointF p)
        {
            l = Math.Min(l, p.X);
            t = Math.Min(t, p.Y);
            r = Math.Max(r, p.X);
            b = Math.Max(b, p.Y);
        }
        if (_edit != null)
        {
            foreach (var q in _edit.Selection)
                for (int i = 0; i + 1 < q.Length; i += 2) Add(ToView(q[i], q[i + 1], f));
            if (l == float.MaxValue && _edit.Caret is { } c)
            {
                Add(ToView(c.X1, c.Y1, f));
                Add(ToView(c.X2, c.Y2, f));
            }
        }
        if (l == float.MaxValue) return new Rect(0, 0, Width, Height / 2);
        return new Rect((int)l, (int)t, (int)Math.Ceiling(r), (int)Math.Ceiling(b));
    }

    /// <summary>Runs one of the menu's (or TalkBack's, or the keyboard's) clipboard actions; true when it was one.</summary>
    internal bool ContextAction(int id)
    {
        if (_edit == null || InputBlocked) return false;
        var editor = _edit.Editor;
        if (id == global::Android.Resource.Id.Cut) editor.Cut();
        else if (id == global::Android.Resource.Id.Copy) editor.Copy();
        else if (id == global::Android.Resource.Id.Paste) editor.Paste();
        else if (id == global::Android.Resource.Id.SelectAll)
        {
            editor.SelectAll();
            _selectionHandles = editor.HasSelection;
            if (_selectionHandles) Post(ShowActions);
            return true;
        }
        else return false;
        _selectionHandles = false;
        _caretHandle = false;
        return true;
    }

    private bool ClipboardHasText()
    {
        var clipboard = Context?.GetSystemService(Context.ClipboardService)?.JavaCast<global::Android.Content.ClipboardManager>();
        // Only whether there is something: the clipboard's text is read when Paste is chosen.
        return clipboard?.HasPrimaryClip == true;
    }

    private sealed class SelectionActions(ContentEditView view) : ActionMode.Callback2
    {
        public override bool OnCreateActionMode(ActionMode? mode, IMenu? menu) => Fill(menu);

        public override bool OnPrepareActionMode(ActionMode? mode, IMenu? menu) => Fill(menu);

        private bool Fill(IMenu? menu)
        {
            if (menu == null || view._edit == null) return false;
            menu.Clear();
            var context = view.Context!;
            bool selection = view._edit.Editor.HasSelection;
            if (selection)
            {
                menu.Add(0, global::Android.Resource.Id.Cut, 0, context.GetString(global::Android.Resource.String.Cut))?.SetShowAsAction(ShowAsAction.Always);
                menu.Add(0, global::Android.Resource.Id.Copy, 1, context.GetString(global::Android.Resource.String.Copy))?.SetShowAsAction(ShowAsAction.Always);
            }
            if (view.ClipboardHasText())
                menu.Add(0, global::Android.Resource.Id.Paste, 2, context.GetString(global::Android.Resource.String.Paste))?.SetShowAsAction(ShowAsAction.Always);
            if (view._edit.Editor.SelectionLength < view._edit.Editor.Text.Length)
                menu.Add(0, global::Android.Resource.Id.SelectAll, 3, context.GetString(global::Android.Resource.String.SelectAll))?.SetShowAsAction(ShowAsAction.Always);
            return menu.HasVisibleItems;
        }

        public override bool OnActionItemClicked(ActionMode? mode, IMenuItem? item)
        {
            if (item == null) return false;
            bool done = view.ContextAction(item.ItemId);
            if (done && item.ItemId != global::Android.Resource.Id.SelectAll) mode?.Finish();
            return done;
        }

        public override void OnDestroyActionMode(ActionMode? mode)
        {
            if (ReferenceEquals(view._actions, mode)) view._actions = null;
        }

        public override void OnGetContentRect(ActionMode? mode, View? v, Rect? outRect) => outRect?.Set(view.ActionsRect());
    }

    // ------------------------------------------------------------------ keeping the caret in sight

    /// <summary>Brings the caret into sight (the edit's first layout came).</summary>
    public void RevealCaret() => KeepCaretInView();

    /// <summary>Moves the page so the caret (and its handle) can be seen above the keyboard.</summary>
    private void KeepCaretInView()
    {
        if (_edit == null || _multiTouch || _handleDrag != HandleKind.None) return;
        var f = Fit();
        if (CaretOnView(_edit.Editor.Caret, f) is not { } c) return;
        var top = new PointF(c.Bottom.X - c.Down.X * c.Length, c.Bottom.Y - c.Down.Y * c.Length);
        float r = HandleRadius * 3;
        var area = new RectF(Math.Min(c.Bottom.X, top.X) - r, Math.Min(c.Bottom.Y, top.Y) - r / 2, Math.Max(c.Bottom.X, top.X) + r, Math.Max(c.Bottom.Y, top.Y) + r);
        ScrollIntoView(area, 8 * _density);
    }

    // ------------------------------------------------------------------ the caret's blink

    private void StartBlink()
    {
        StopBlink();
        _blink = new Java.Lang.Runnable(Blink);
        PostDelayed(_blink, 500);
    }

    private void Blink()
    {
        if (_edit == null || _blink == null) return;
        _caretOn = !_caretOn;
        Invalidate();
        PostDelayed(_blink, 500);
    }

    private void StopBlink()
    {
        if (_blink != null) RemoveCallbacks(_blink);
        _blink = null;
        _caretOn = true;
    }

    protected override void OnFocusChanged(bool gainFocus, [GeneratedEnum] FocusSearchDirection direction, Rect? previouslyFocusedRect)
    {
        base.OnFocusChanged(gainFocus, direction, previouslyFocusedRect);
        if (!gainFocus) HideActions();
        Invalidate();
    }

    protected override void OnDetachedFromWindow()
    {
        StopBlink();
        HideActions();
        base.OnDetachedFromWindow();
    }

    // ------------------------------------------------------------------ drawing

    private void DrawText(Canvas canvas, (float Scale, float Left, float Top) f)
    {
        var edit = _edit!;
        var editor = edit.Editor;
        var covered = edit.Covered;
        foreach (var box in _boxes)
            if (!(box.Kind == PdfEngine.Vector.Editing.PdfEditTarget.Text && covered.Contains(box.Id)))
                canvas.DrawRect(ToView(box.Shown, f), box.Kind == PdfEngine.Vector.Editing.PdfEditTarget.Image ? _imageOutline : _textOutline);

        var bounds = edit.EditBounds;
        var area = ToView(new RectF((float)bounds.X, (float)bounds.Y, (float)(bounds.X + bounds.Width), (float)(bounds.Y + bounds.Height)), f);
        if (editor.IsModified)
        {
            // The engine's drawing, when it is of the edit as it is and covers what the edit covers now.
            var shown = new RectF((float)bounds.X + 0.5f, (float)bounds.Y + 0.5f, (float)(bounds.X + bounds.Width) - 0.5f, (float)(bounds.Y + bounds.Height) - 0.5f);
            if (_live is { IsRecycled: false } live && _liveVersion == editor.Version && _liveShown.Contains(shown))
            {
                canvas.DrawBitmap(live, null, ToView(_liveShown, f), _pagePaint);
            }
            else
            {
                // Until the page's own drawing of the edit comes: the characters where the layout puts them.
                canvas.DrawRect(area, _paper);
                DrawGlyphs(canvas, edit, f);
            }
        }
        foreach (var r in edit.Overlapped)
            canvas.DrawRect(ToView(new RectF((float)r.X, (float)r.Y, (float)(r.X + r.Width), (float)(r.Y + r.Height)), f), _overlapPaint);
        var outline = new RectF(area);
        outline.Inset(-3 * _density, -3 * _density);
        canvas.DrawRect(outline, _editOutline);

        foreach (var q in edit.Selection)
        {
            using var path = new Path();
            var a = ToView(q[0], q[1], f);
            path.MoveTo(a.X, a.Y);
            for (int i = 2; i + 1 < q.Length; i += 2)
            {
                var p = ToView(q[i], q[i + 1], f);
                path.LineTo(p.X, p.Y);
            }
            path.Close();
            canvas.DrawPath(path, _selectionPaint);
        }

        if (_bridge is { HasComposing: true } bridge && editor.Layout is { } layout && editor.HasLayout)
        {
            // The text being composed, underlined along its lines.
            for (int i = bridge.ComposingStart; i < Math.Min(bridge.ComposingEnd, editor.Text.Length); i++)
            {
                if (layout.Carets[i].Line != layout.Carets[i + 1].Line) continue;
                if (edit.CaretAt(i) is not { } a || edit.CaretAt(i + 1) is not { } b) continue;
                var p0 = ToView(a.X1 + (a.X2 - a.X1) * 0.12, a.Y1 + (a.Y2 - a.Y1) * 0.12, f);
                var p1 = ToView(b.X1 + (b.X2 - b.X1) * 0.12, b.Y1 + (b.Y2 - b.Y1) * 0.12, f);
                canvas.DrawLine(p0.X, p0.Y, p1.X, p1.Y, _composingPaint);
            }
        }

        if (!editor.HasSelection && _caretOn && IsFocused && !InputBlocked && edit.Caret is { } caret)
        {
            var b = ToView(caret.X1, caret.Y1, f);
            var t = ToView(caret.X2, caret.Y2, f);
            canvas.DrawLine(b.X, b.Y, t.X, t.Y, _caretPaint);
        }

        float radius = HandleRadius;
        foreach (var h in Handles(f))
        {
            using var path = new Path();
            var along = new PointF(h.Down.Y, -h.Down.X);
            if (h.Kind == HandleKind.Caret)
            {
                // A drop hanging from the caret.
                path.MoveTo(h.Anchor.X, h.Anchor.Y);
                path.LineTo(h.Centre.X + along.X * radius * 0.9f, h.Centre.Y + along.Y * radius * 0.9f);
                path.LineTo(h.Centre.X - along.X * radius * 0.9f, h.Centre.Y - along.Y * radius * 0.9f);
                path.Close();
            }
            else
            {
                // A disc with its corner at the selection's end, towards the selected text.
                path.MoveTo(h.Anchor.X, h.Anchor.Y);
                path.LineTo(h.Anchor.X + h.Down.X * radius, h.Anchor.Y + h.Down.Y * radius);
                path.LineTo(h.Centre.X, h.Centre.Y);
                float side = h.Kind == HandleKind.Start ? -1 : 1;
                path.LineTo(h.Anchor.X + along.X * radius * side, h.Anchor.Y + along.Y * radius * side);
                path.Close();
            }
            canvas.DrawPath(path, _handle);
            canvas.DrawCircle(h.Centre.X, h.Centre.Y, radius, _handle);
        }
    }

    private void DrawGlyphs(Canvas canvas, ViewerTextEdit edit, (float Scale, float Left, float Top) f)
    {
        foreach (var g in edit.Glyphs)
        {
            var look = g.Look;
            _glyphPaint.SetTypeface(TypefaceOf(look));
            _glyphPaint.TextSize = (float)(look.Size * f.Scale);
            _glyphPaint.Color = Color.Rgb(ToByte(look.Color.R), ToByte(look.Color.G), ToByte(look.Color.B));
            var at = ToView(g.X, g.Y, f);
            canvas.Save();
            canvas.Translate(at.X, at.Y);
            if (Math.Abs(g.Angle) > 0.01) canvas.Rotate((float)g.Angle);
            canvas.DrawText(g.Text, 0, 0, _glyphPaint);
            canvas.Restore();
        }

        static int ToByte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    /// <summary>The system's sans serif, serif or monospace face nearest a font family, in its weight and slant.</summary>
    private Typeface? TypefaceOf(TextLook look)
    {
        string family = look.FontFamily.ToLowerInvariant();
        int kind = family.Contains("courier") || family.Contains("mono") || family.Contains("consol") ? 2
            : family.Contains("times") || family.Contains("serif") && !family.Contains("sans") || family.Contains("georgia") || family.Contains("garamond") || family.Contains("cambria") ? 1
            : 0;
        var style = look.Bold && look.Italic ? TypefaceStyle.BoldItalic : look.Bold ? TypefaceStyle.Bold : look.Italic ? TypefaceStyle.Italic : TypefaceStyle.Normal;
        if (!_typefaces.TryGetValue((kind, style), out var face))
        {
            var basis = kind switch { 2 => Typeface.Monospace, 1 => Typeface.Serif, _ => Typeface.SansSerif };
            face = Typeface.Create(basis, style);
            _typefaces[(kind, style)] = face;
        }
        return face;
    }

    // ------------------------------------------------------------------ TalkBack

    /// <summary>Tells TalkBack what changed: the text (what went and what came) and the caret or selection.</summary>
    private void Announce()
    {
        if (_edit == null) return;
        var manager = Context?.GetSystemService(Context.AccessibilityService)?.JavaCast<AccessibilityManager>();
        string text = _bridge!.Text;
        int start = _edit.Editor.SelectionStart, end = _edit.Editor.SelectionEnd;
        string before = _spokenText;
        int beforeStart = _spokenStart, beforeEnd = _spokenEnd;
        _spokenText = text;
        (_spokenStart, _spokenEnd) = (start, end);
        if (manager?.IsEnabled != true) return;
        if (text != before)
        {
            int prefix = 0;
            while (prefix < before.Length && prefix < text.Length && before[prefix] == text[prefix]) prefix++;
            int suffix = 0;
            while (suffix < before.Length - prefix && suffix < text.Length - prefix && before[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
            var changed = NewEvent(EventTypes.ViewTextChanged);
            changed.FromIndex = prefix;
            changed.RemovedCount = before.Length - prefix - suffix;
            changed.AddedCount = text.Length - prefix - suffix;
            changed.BeforeTextFormatted = new Java.Lang.String(before);
            changed.Text?.Add(new Java.Lang.String(text));
            changed.ClassName = "android.widget.EditText";
            SendAccessibilityEventUnchecked(changed);
        }
        if (text != before || start != beforeStart || end != beforeEnd)
        {
            var moved = NewEvent(EventTypes.ViewTextSelectionChanged);
            moved.FromIndex = start;
            moved.ToIndex = end;
            moved.ItemCount = text.Length;
            moved.Text?.Add(new Java.Lang.String(text));
            moved.ClassName = "android.widget.EditText";
            SendAccessibilityEventUnchecked(moved);
        }
    }

    private string _spokenText = "";
    private int _spokenStart, _spokenEnd;

    private AccessibilityEvent NewEvent(EventTypes type)
    {
#pragma warning disable CA1422 // obsolete from Android 13, the way on every version this app supports
        var e = AccessibilityEvent.Obtain(type)!;
#pragma warning restore CA1422
        e.PackageName = Context?.PackageName;
        e.SetSource(this);
        return e;
    }

    public override void OnInitializeAccessibilityNodeInfo(AccessibilityNodeInfo? info)
    {
        base.OnInitializeAccessibilityNodeInfo(info);
        if (info == null || _edit == null || _bridge == null) return;
        info.ClassName = "android.widget.EditText";
        info.ContentDescription = null;
        info.TextFormatted = new Java.Lang.String(_bridge.Text);
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) info.HintTextFormatted = new Java.Lang.String("Paragraph text");
        info.Editable = true;
        info.MultiLine = true;
        info.Focusable = true;
        info.InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine;
        info.SetTextSelection(_bridge.SelectionStart, _bridge.SelectionEnd);
        info.MovementGranularities = MovementGranularity.Character | MovementGranularity.Word | MovementGranularity.Line;
        info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionSetSelection);
        info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionSetText);
        info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionNextAtMovementGranularity);
        info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionPreviousAtMovementGranularity);
        if (_edit.Editor.HasSelection)
        {
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionCut);
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionCopy);
        }
        info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionPaste);
    }

    public override bool PerformAccessibilityAction([GeneratedEnum] global::Android.Views.Accessibility.Action action, Bundle? arguments)
    {
        if (_edit == null || _bridge == null || InputBlocked) return base.PerformAccessibilityAction(action, arguments);
        var editor = _edit.Editor;
        switch (action)
        {
            case global::Android.Views.Accessibility.Action.SetSelection:
            {
                int start = arguments?.GetInt(AccessibilityNodeInfo.ActionArgumentSelectionStartInt, -1) ?? -1;
                int end = arguments?.GetInt(AccessibilityNodeInfo.ActionArgumentSelectionEndInt, -1) ?? -1;
                if (start < 0 || end < 0) editor.MoveTo(editor.Caret);
                else editor.Select(start, end);
                return true;
            }
            case global::Android.Views.Accessibility.Action.SetText:
            {
                string text = arguments?.GetCharSequence(AccessibilityNodeInfo.ActionArgumentSetTextCharsequence) ?? "";
                editor.SelectAll();
                editor.Insert(text.Replace("\r\n", "\n").Replace('\n', ParagraphEditor.Separator));
                return true;
            }
            case global::Android.Views.Accessibility.Action.Cut:
                return ContextAction(global::Android.Resource.Id.Cut);
            case global::Android.Views.Accessibility.Action.Copy:
                return ContextAction(global::Android.Resource.Id.Copy);
            case global::Android.Views.Accessibility.Action.Paste:
                return ContextAction(global::Android.Resource.Id.Paste);
            case global::Android.Views.Accessibility.Action.NextAtMovementGranularity:
            case global::Android.Views.Accessibility.Action.PreviousAtMovementGranularity:
            {
                bool next = action == global::Android.Views.Accessibility.Action.NextAtMovementGranularity;
                var granularity = (MovementGranularity)(arguments?.GetInt(AccessibilityNodeInfo.ActionArgumentMovementGranularityInt, 0) ?? 0);
                bool extend = arguments?.GetBoolean(AccessibilityNodeInfo.ActionArgumentExtendSelectionBoolean, false) ?? false;
                CaretMove? move = granularity switch
                {
                    MovementGranularity.Character => next ? CaretMove.CharRight : CaretMove.CharLeft,
                    MovementGranularity.Word => next ? CaretMove.WordRight : CaretMove.WordLeft,
                    MovementGranularity.Line => next ? CaretMove.LineDown : CaretMove.LineUp,
                    _ => null,
                };
                if (move is not { } m) return false;
                int before = editor.Caret;
                editor.Move(m, extend);
                return editor.Caret != before;
            }
        }
        return base.PerformAccessibilityAction(action, arguments);
    }
}
