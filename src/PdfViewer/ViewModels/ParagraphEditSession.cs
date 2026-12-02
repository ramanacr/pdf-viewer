using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfEngine.Geometry;
using PdfEngine.Vector.Editing;
using PdfViewer.Editing;
using PdfViewer.Services;

namespace PdfViewer.ViewModels;

/// <summary>A character to draw while its paragraph is edited: its origin on the baseline (normalized to the unrotated page), the baseline's angle as seen (clockwise, degrees), and its look.</summary>
public readonly record struct ShownGlyph(string Text, Point Origin, double Angle, TextLook Look);

/// <summary>
/// A paragraph edited on the page: the <see cref="ParagraphEditor"/>, the engine's layout of it after
/// every change (asked for off the UI thread, one at a time, the latest change winning), and what the
/// page shows from that layout, normalized to the unrotated page with a top-left origin like every
/// overlay: the caret, the selection, the lines, the characters, and the paragraph drawn in its real
/// fonts once typing pauses. Also the look at the caret, for the formatting bar.
/// </summary>
public sealed partial class ParagraphEditSession : ObservableObject, IDisposable
{
    private readonly MainViewModel _owner;
    private readonly PageViewModel _page;
    private readonly LiveParagraphRenderer? _live;
    private readonly object _gate = new();
    private bool _previewRunning, _disposed;
    // The paragraph as it was at the last change, waiting for its layout (taken when the change is made, so
    // the layout work never reads the editor while it changes).
    private PreviewRequest? _wanted;
    private TaskCompletionSource? _idle;
    private int _liveVersion = -1;

    internal ParagraphEditSession(MainViewModel owner, ContentEditItem item, PageViewModel page, ITextClipboard? clipboard, LiveParagraphRenderer? live)
    {
        _owner = owner;
        _page = page;
        _live = live;
        Item = item;
        var c = item.Color;
        var look = new TextLook(item.FontFamily ?? item.FontName, item.FontSize, item.Bold, item.Italic, new TextRgb(c.R / 255.0, c.G / 255.0, c.B / 255.0));
        Editor = new ParagraphEditor(item.Text, item.Runs, item.Alignment, look, clipboard);
        Editor.Changed += OnEditorChanged;
        EditBounds = item.Bounds;
        RefreshLook();
        RequestPreview();
    }

    public ContentEditItem Item { get; }
    public ParagraphEditor Editor { get; }
    /// <summary>The revision the edit was begun on (its paragraph's id belongs to it).</summary>
    internal byte[]? BeganOn { get; init; }

    /// <summary>Raised when what is drawn changed: the caret, the selection, the layout or the live drawing.</summary>
    public event EventHandler? GeometryChanged;

    /// <summary>The caret's line (bottom, top), when there is a layout.</summary>
    public (Point Bottom, Point Top)? Caret { get; private set; }
    /// <summary>The selection: an area of four corners per line.</summary>
    public IReadOnlyList<Point[]> SelectionAreas { get; private set; } = Array.Empty<Point[]>();
    /// <summary>The laid-out lines' boxes.</summary>
    public IReadOnlyList<Rect> LineBounds { get; private set; } = Array.Empty<Rect>();
    /// <summary>The characters as the layout places them (drawn until the live drawing of this version comes).</summary>
    public IReadOnlyList<ShownGlyph> Glyphs { get; private set; } = Array.Empty<ShownGlyph>();
    /// <summary>The paragraph as it was together with as it is laid out now: what the edited paragraph covers.</summary>
    public Rect EditBounds { get; private set; }
    /// <summary>The paragraph reaches past where it used to end.</summary>
    public bool Overflows { get; private set; }
    /// <summary>The paragraph drawn in its real fonts (from the engine), and where it goes.</summary>
    public LiveRender? LiveImage { get; private set; }
    /// <summary>The live drawing is of the paragraph as it is now.</summary>
    public bool IsLiveImageCurrent => LiveImage != null && _liveVersion == Editor.Version;
    /// <summary>Why the paragraph cannot be laid out, when it cannot.</summary>
    public string? Problem { get; private set; }

    /// <summary>The pages are shown with their colours inverted.</summary>
    public bool IsNightMode => _owner.IsNightMode;

    /// <summary>Device pixels per DIP where the page is shown (set by the view; the live drawing is made at it).</summary>
    public double DevicePixelsPerDip { get; set; } = 1;

    // ------------------------------------------------------------------ the formatting bar

    /// <summary>The family at the caret or of the selection (null: mixed).</summary>
    [ObservableProperty]
    private string? _fontFamilyAtCaret;

    /// <summary>The size in points (null: mixed).</summary>
    [ObservableProperty]
    private double? _fontSizeAtCaret;

    [ObservableProperty]
    private bool? _isBold;

    [ObservableProperty]
    private bool? _isItalic;

    [ObservableProperty]
    private Color? _colorAtCaret;

    [ObservableProperty]
    private PdfTextAlignment _alignment;

    [RelayCommand]
    private void ToggleBold() => Editor.ToggleBold();

    [RelayCommand]
    private void ToggleItalic() => Editor.ToggleItalic();

    [RelayCommand]
    private void Align(PdfTextAlignment alignment) => Editor.SetAlignment(alignment);

    public void SetFontFamily(string family)
    {
        if (!string.IsNullOrWhiteSpace(family)) Editor.Format(new TextFormat(FontFamily: family.Trim()));
    }

    public void SetFontSize(double points)
    {
        if (points is >= 1 and <= 1000) Editor.Format(new TextFormat(Size: points));
    }

    public void SetColor(Color color) => Editor.Format(new TextFormat(Color: new TextRgb(color.R / 255.0, color.G / 255.0, color.B / 255.0)));

    [RelayCommand]
    private Task<bool> CommitAsync() => _owner.CommitTextEditAsync(this);

    [RelayCommand]
    private void Cancel() => _owner.CancelTextEdit();

    private void RefreshLook()
    {
        var look = Editor.CurrentLook();
        FontFamilyAtCaret = look.FontFamily;
        FontSizeAtCaret = look.Size is { } size ? Math.Round(size, 1) : null;
        IsBold = look.Bold;
        IsItalic = look.Italic;
        ColorAtCaret = look.Color is { } c ? Color.FromRgb(Byte(c.R), Byte(c.G), Byte(c.B)) : null;
        Alignment = Editor.Alignment;
    }

    private static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    // ------------------------------------------------------------------ positions

    /// <summary>The caret position nearest a point normalized to the unrotated page.</summary>
    public int HitTest(Point normalized)
    {
        var crop = Item.CropBox;
        return Editor.HitTest(new PdfPoint(crop.X + normalized.X * crop.Width, crop.Y + (1 - normalized.Y) * crop.Height));
    }

    private Point Normalize(PdfPoint p)
    {
        var crop = Item.CropBox;
        return new Point((p.X - crop.X) / crop.Width, 1 - (p.Y - crop.Y) / crop.Height);
    }

    private void OnEditorChanged(object? sender, ParagraphChange change)
    {
        if (_disposed) return;
        if (change.HasFlag(ParagraphChange.Content)) RequestPreview();
        UpdateGeometry();
        RefreshLook();
    }

    /// <summary>What is drawn, from the layout (kept as it was while the layout is of an earlier text).</summary>
    private void UpdateGeometry()
    {
        if (Editor.HasLayout)
        {
            Caret = Editor.CaretLine() is { } caret ? (Normalize(caret.Bottom), Normalize(caret.Top)) : null;
            SelectionAreas = Editor.SelectionAreas().Select(q => new[] { Normalize(q.A), Normalize(q.B), Normalize(q.C), Normalize(q.D) }).ToList();
            Glyphs = Editor.Glyphs().Select(g => new ShownGlyph(g.Text, Normalize(g.Origin), -g.AngleDegrees, g.Look)).ToList();
            var layout = Editor.Layout!;
            LineBounds = layout.Lines.Select(l => MainViewModel.Normalize(l.Bounds, Item.CropBox)).ToList();
            EditBounds = layout.Lines.Count > 0 ? Rect.Union(Item.Bounds, MainViewModel.Normalize(layout.Bounds, Item.CropBox)) : Item.Bounds;
            Overflows = layout.Overflows;
        }
        GeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ layout and live drawing

    private sealed record PreviewRequest(PdfReplaceText Edit, int Version, bool Modified);

    /// <summary>Asks for a layout of the paragraph as it is now; while one is being made, the newest change waits and wins.</summary>
    private void RequestPreview()
    {
        var request = new PreviewRequest(Editor.ToEdit(Item.PageNumber, Item.Id), Editor.Version, Editor.IsModified);
        lock (_gate)
        {
            _wanted = request;
            if (_previewRunning) return;
            _previewRunning = true;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _ = RunPreviewsAsync();
    }

    /// <summary>
    /// Takes the wanted layout, or stops (and says so to whoever waits) when none is wanted: in one
    /// lock with the check, so a request made meanwhile either is taken or starts a new loop.
    /// </summary>
    private PreviewRequest? NextPreview()
    {
        TaskCompletionSource? idle;
        lock (_gate)
        {
            if (_wanted is { } request && !_disposed)
            {
                _wanted = null;
                return request;
            }
            _wanted = null;
            _previewRunning = false;
            idle = _idle;
            _idle = null;
        }
        idle?.TrySetResult();
        return null;
    }

    private async Task RunPreviewsAsync()
    {
        while (NextPreview() is { } request)
        {
            try
            {
                var preview = await _owner.PreviewTextAsync(request.Edit);
                Problem = null;
                if (_disposed || preview.Text != Editor.Text) continue; // the text changed meanwhile: the next layout is coming
                Editor.SetLayout(preview); // updates what is drawn
            }
            catch (Exception ex) when (!IsCritical(ex))
            {
                // The layout is kept as it was; the next change tries again.
                Problem = ex.Message;
                continue;
            }
            bool newer;
            lock (_gate) newer = _wanted != null;
            if (!newer) _ = DrawLiveAsync(request);
        }
    }

    private static bool IsCritical(Exception ex) => ex is OutOfMemoryException or StackOverflowException or AccessViolationException;

    /// <summary>Completes when no layout is being made (tests wait on it).</summary>
    public Task WhenLaidOutAsync() => _idle?.Task ?? Task.CompletedTask;

    /// <summary>Draws the edited paragraph in its real fonts once typing pauses (nothing to draw while it is as the page has it).</summary>
    private async Task DrawLiveAsync(PreviewRequest drawn)
    {
        if (_live == null) return;
        if (!drawn.Modified)
        {
            _live.Cancel();
            SetLive(null, -1);
            return;
        }
        // A little around the paragraph, so the edges of what it covered are drawn again too.
        var crop = Item.CropBox;
        var region = EditBounds;
        region.Inflate(2 / crop.Width, 2 / crop.Height);
        var request = new LiveRenderRequest(drawn.Edit, crop, _page.IntrinsicRotation, region, _page.DisplayScale * DevicePixelsPerDip, _owner.IsNightMode);
        LiveRender? render;
        try
        {
            render = await _live.RenderAsync(request);
        }
        catch (Exception ex) when (!IsCritical(ex))
        {
            render = null; // the drawing from the layout stays
        }
        if (_disposed || render == null || drawn.Version != Editor.Version) return;
        SetLive(render, drawn.Version);
    }

    /// <summary>Draws the live result again (the zoom changed).</summary>
    public void Redraw()
    {
        if (!_disposed && Editor.HasLayout) _ = DrawLiveAsync(new PreviewRequest(Editor.ToEdit(Item.PageNumber, Item.Id), Editor.Version, Editor.IsModified));
    }

    private void SetLive(LiveRender? render, int version)
    {
        LiveImage = render;
        _liveVersion = version;
        GeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ends the session: no more layouts or drawings; the editor is left as it is.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Editor.Changed -= OnEditorChanged;
        _live?.Dispose();
    }
}
