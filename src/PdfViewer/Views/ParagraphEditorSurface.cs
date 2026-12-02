using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PdfViewer.Editing;
using PdfViewer.ViewModels;

namespace PdfViewer.Views;

/// <summary>
/// A paragraph edited on the page itself: the caret and the selection drawn where the engine lays the
/// text out, keys and typed text (IME and dead keys included, through text input), mouse selection,
/// and the edited paragraph shown as it will be written: the engine's drawing of it once typing
/// pauses, its characters placed by the layout until then. It covers the page in unrotated page space
/// (like the layer it is in) but takes the mouse only over the paragraph.
/// </summary>
public sealed class ParagraphEditorSurface : FrameworkElement
{
    private static readonly Brush SelectionFill = Freeze(new SolidColorBrush(Color.FromArgb(0x66, SystemColors.HighlightColor.R, SystemColors.HighlightColor.G, SystemColors.HighlightColor.B)));
    private static readonly Pen FramePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8))), 1) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) });
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private readonly ParagraphEditSession _session;
    private readonly DispatcherTimer _blink;
    private readonly bool _blinks;
    private readonly Dictionary<(string, bool, bool), Typeface> _typefaces = new();
    private bool _caretShown = true;
    private bool _dragging;
    private string _lastText;

    public ParagraphEditorSurface(ParagraphEditSession session)
    {
        _session = session;
        _lastText = session.Editor.Text;
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        InputMethod.SetIsInputMethodEnabled(this, true);
        AutomationProperties.SetName(this, "Paragraph text");
        AutomationProperties.SetHelpText(this, "Ctrl+Enter keeps the change, Esc cancels it.");
        var blinkTime = CaretBlinkTime();
        _blinks = blinkTime != null;
        _blink = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = blinkTime ?? TimeSpan.FromMilliseconds(530) };
        Attach();
        Loaded += (_, _) =>
        {
            Attach();
            _session.DevicePixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        };
        // Taken out of the window without CloseSurface (its page scrolled away, the tab closed): stop blinking and listening.
        Unloaded += (_, _) => Detach();
    }

    public ParagraphEditSession Session => _session;

    /// <summary>Ctrl+Enter.</summary>
    public event EventHandler? CommitRequested;
    /// <summary>Esc.</summary>
    public event EventHandler? CancelRequested;
    /// <summary>Keyboard focus went to another element of the window.</summary>
    public event EventHandler? FocusLeft;

    private bool _attached;

    /// <summary>Listens to the session and blinks (again, when the surface is loaded back).</summary>
    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        _session.GeometryChanged += OnGeometryChanged;
        _blink.Tick += OnBlink;
        InvalidateVisual();
    }

    /// <summary>Stops listening to the session and blinking (the surface is being removed).</summary>
    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _session.GeometryChanged -= OnGeometryChanged;
        _blink.Stop();
        _blink.Tick -= OnBlink;
    }

    private void OnGeometryChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnGeometryChanged(sender, e));
            return;
        }
        RestartBlink();
        InvalidateVisual();
        if (_session.Editor.Text != _lastText && AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged)
            && UIElementAutomationPeer.FromElement(this) is { } peer)
            peer.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, _lastText, _session.Editor.Text);
        _lastText = _session.Editor.Text;
    }

    // ------------------------------------------------------------------ caret blinking

    [DllImport("user32.dll")]
    private static extern uint GetCaretBlinkTime();

    /// <summary>The system's caret blink time; null when the caret does not blink.</summary>
    private static TimeSpan? CaretBlinkTime()
    {
        try
        {
            uint ms = GetCaretBlinkTime();
            return ms is 0 or uint.MaxValue ? null : TimeSpan.FromMilliseconds(ms);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return TimeSpan.FromMilliseconds(530);
        }
    }

    private void RestartBlink()
    {
        _caretShown = true;
        _blink.Stop();
        if (IsKeyboardFocused && _blinks) _blink.Start();
    }

    private void OnBlink(object? sender, EventArgs e)
    {
        _caretShown = !_caretShown;
        InvalidateVisual();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        RestartBlink();
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _blink.Stop();
        InvalidateVisual();
        // Null: the window lost focus (another program); the edit goes on when it comes back.
        if (e.NewFocus != null) FocusLeft?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ keys and text

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        bool ctrl = modifiers.HasFlag(ModifierKeys.Control);
        if (key == Key.Escape)
        {
            e.Handled = true;
            CancelRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (key == Key.Enter && ctrl)
        {
            e.Handled = true;
            CommitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (modifiers.HasFlag(ModifierKeys.Alt) || ToEditorKey(key) is not { } editorKey) return;
        var editorModifiers = (ctrl ? EditorModifiers.Control : EditorModifiers.None)
            | (modifiers.HasFlag(ModifierKeys.Shift) ? EditorModifiers.Shift : EditorModifiers.None);
        if (_session.Editor.HandleKey(editorKey, editorModifiers))
        {
            e.Handled = true;
            RestartBlink();
        }
    }

    private static EditorKey? ToEditorKey(Key key) => key switch
    {
        Key.Left => EditorKey.Left,
        Key.Right => EditorKey.Right,
        Key.Up => EditorKey.Up,
        Key.Down => EditorKey.Down,
        Key.Home => EditorKey.Home,
        Key.End => EditorKey.End,
        Key.Back => EditorKey.Backspace,
        Key.Delete => EditorKey.Delete,
        Key.Insert => EditorKey.Insert,
        Key.Enter => EditorKey.Enter,
        Key.Tab => EditorKey.Tab,
        Key.A => EditorKey.A,
        Key.B => EditorKey.B,
        Key.C => EditorKey.C,
        Key.E => EditorKey.E,
        Key.I => EditorKey.I,
        Key.J => EditorKey.J,
        Key.L => EditorKey.L,
        Key.R => EditorKey.R,
        Key.V => EditorKey.V,
        Key.X => EditorKey.X,
        Key.Y => EditorKey.Y,
        Key.Z => EditorKey.Z,
        _ => null,
    };

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (string.IsNullOrEmpty(e.Text)) return;
        _session.Editor.Type(e.Text); // control characters (Ctrl+letter) are dropped by the editor
        e.Handled = true;
    }

    // ------------------------------------------------------------------ mouse

    private Rect Region()
    {
        var r = ToScreen(_session.EditBounds);
        r.Inflate(4, 4);
        return r;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        Region().Contains(hitTestParameters.HitPoint) || IsMouseCaptured ? new PointHitTestResult(this, hitTestParameters.HitPoint) : null;

    private int IndexAt(Point p) => ActualWidth > 0 && ActualHeight > 0 ? _session.HitTest(new Point(p.X / ActualWidth, p.Y / ActualHeight)) : _session.Editor.Caret;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        Focus();
        var editor = _session.Editor;
        int index = IndexAt(e.GetPosition(this));
        switch (e.ClickCount)
        {
            case 2:
                editor.SelectWordAt(index);
                break;
            case >= 3:
                editor.SelectAll();
                break;
            default:
                editor.MoveTo(index, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                _dragging = CaptureMouse();
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        int index = IndexAt(e.GetPosition(this));
        if (index != _session.Editor.Caret) _session.Editor.Select(_session.Editor.Anchor, index);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    // ------------------------------------------------------------------ drawing

    private Point ToScreen(Point normalized) => new(normalized.X * ActualWidth, normalized.Y * ActualHeight);

    private Rect ToScreen(Rect normalized) => new(normalized.X * ActualWidth, normalized.Y * ActualHeight, normalized.Width * ActualWidth, normalized.Height * ActualHeight);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var editor = _session.Editor;
        bool night = _session.IsNightMode;

        // The paragraph as edited, over the page's own drawing of it.
        if (editor.IsModified)
        {
            if (_session.IsLiveImageCurrent && _session.LiveImage is { } live)
                dc.DrawImage(live.Image, ToScreen(live.Bounds));
            else
                DrawFromLayout(dc, night);
        }

        var frame = Region();
        frame.Inflate(-2, -2);
        dc.DrawRectangle(null, FramePen, frame);

        foreach (var area in _session.SelectionAreas) dc.DrawGeometry(SelectionFill, null, Polygon(area));

        if (_caretShown && IsKeyboardFocused && _session.Caret is { } caret)
        {
            var pen = new Pen(night ? Brushes.White : Brushes.Black, SystemParameters.CaretWidth);
            dc.DrawLine(pen, ToScreen(caret.Bottom), ToScreen(caret.Top));
        }
    }

    private Geometry Polygon(Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(ToScreen(points[0]), true, true);
            for (int i = 1; i < points.Length; i++) g.LineTo(ToScreen(points[i]), false, false);
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>The edited characters where the layout puts them, in their families, sizes, weights and colours, over a backdrop hiding the paragraph as it was.</summary>
    private void DrawFromLayout(DrawingContext dc, bool night)
    {
        var crop = _session.Item.CropBox;
        if (crop.Width <= 0) return;
        double dipsPerUnit = ActualWidth / crop.Width;
        var backdrop = ToScreen(_session.EditBounds);
        backdrop.Inflate(2, 2);
        dc.DrawRectangle(night ? Brushes.Black : Brushes.White, null, backdrop);
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var glyph in _session.Glyphs)
        {
            var look = glyph.Look;
            double size = look.Size * dipsPerUnit;
            if (size < 0.5) continue;
            var c = look.Color;
            var color = Color.FromRgb(Byte(night ? 1 - c.R : c.R), Byte(night ? 1 - c.G : c.G), Byte(night ? 1 - c.B : c.B));
            var text = new FormattedText(glyph.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, TypefaceOf(look), size,
                new SolidColorBrush(color), pixelsPerDip);
            var origin = ToScreen(glyph.Origin);
            bool turned = Math.Abs(glyph.Angle) > 0.01;
            if (turned) dc.PushTransform(new RotateTransform(glyph.Angle, origin.X, origin.Y));
            dc.DrawText(text, new Point(origin.X, origin.Y - text.Baseline));
            if (turned) dc.Pop();
        }
    }

    private static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    private Typeface TypefaceOf(TextLook look)
    {
        var key = (look.FontFamily, look.Bold, look.Italic);
        if (!_typefaces.TryGetValue(key, out var typeface))
            _typefaces[key] = typeface = new Typeface(new FontFamily(look.FontFamily + ", Arial"), look.Italic ? FontStyles.Italic : FontStyles.Normal,
                look.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        return typeface;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ParagraphEditorAutomationPeer(this);

    /// <summary>An edit box to screen readers: its value is the paragraph's text, and setting it replaces the text.</summary>
    private sealed class ParagraphEditorAutomationPeer : FrameworkElementAutomationPeer, IValueProvider
    {
        public ParagraphEditorAutomationPeer(ParagraphEditorSurface owner) : base(owner) { }

        private ParagraphEditor Editor => ((ParagraphEditorSurface)Owner).Session.Editor;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
        protected override string GetClassNameCore() => nameof(ParagraphEditorSurface);
        protected override bool IsKeyboardFocusableCore() => true;
        public override object? GetPattern(PatternInterface patternInterface) => patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

        public bool IsReadOnly => false;
        public string Value => Editor.Text;

        public void SetValue(string value)
        {
            Editor.SelectAll();
            Editor.Insert(value ?? string.Empty);
        }
    }
}
