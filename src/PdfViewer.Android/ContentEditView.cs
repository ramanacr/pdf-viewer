using Android.Content;
using Android.Graphics;
using Android.Views;
using PdfEngine.Vector.Editing;
using Color = Android.Graphics.Color;

namespace PdfViewer.Android;

/// <summary>
/// One page of "Edit text and images": the rendered page fitted into the view, with its paragraphs
/// and pictures outlined. A tap reports what is under the finger (or the point, for placing new
/// text or a picture); the selected item can be dragged to move it, and a selected picture has a
/// corner handle that resizes it, keeping its proportions. Two fingers zoom and move the page (one
/// finger moves it too while it is zoomed and nothing is dragged); once the page stops, the part
/// shown is drawn again sharp at that zoom (<see cref="ViewSettled"/>, <see cref="SetDetail"/>).
/// A paragraph is edited on the page itself (ContentEditView.Text.cs). Coordinates given to and
/// reported by the view are points of the page as shown (from its top-left corner, after its /Rotate).
/// </summary>
internal sealed partial class ContentEditView : View
{
    /// <summary>A paragraph or picture of the page and its box on the page as shown (points).</summary>
    public sealed record Box(PdfEditTarget Kind, int Id, RectF Shown);

    private enum DragKind { None, Move, Resize, Pan }

    /// <summary>The most the page is zoomed past fitting the view.</summary>
    public const float MaxZoom = 8;

    private readonly float _density;
    private readonly int _touchSlop;
    private readonly Paint _pagePaint = new(PaintFlags.FilterBitmap);
    private readonly Paint _textOutline = new(PaintFlags.AntiAlias);
    private readonly Paint _imageOutline = new(PaintFlags.AntiAlias);
    private readonly Paint _selectedOutline = new(PaintFlags.AntiAlias);
    private readonly Paint _selectedFill = new();
    private readonly Paint _handle = new(PaintFlags.AntiAlias);
    private readonly Paint _handleRing = new(PaintFlags.AntiAlias);
    private readonly Paint _shadow = new();
    private readonly ScaleGestureDetector _pinch;
    private readonly GestureDetector _gestures;

    private Bitmap? _page;
    private float _shownWidth = 1, _shownHeight = 1;
    private IReadOnlyList<Box> _boxes = Array.Empty<Box>();

    // The sharp drawing of the part of the page shown when zoomed, and where it goes (points).
    private Bitmap? _detail;
    private RectF _detailShown = new();

    private float _zoom = 1, _panX, _panY;
    private bool _multiTouch;
    private float _focusX, _focusY;

    private DragKind _drag;
    private bool _dragging;
    private float _downX, _downY, _lastX, _lastY;

    public ContentEditView(Context context, Color accent, Color imageColour) : base(context)
    {
        _density = context.Resources?.DisplayMetrics?.Density ?? 1f;
        _touchSlop = ViewConfiguration.Get(context)?.ScaledTouchSlop ?? (int)(8 * _density);
        Focusable = true;
        FocusableInTouchMode = true;
        Clickable = true;
        _textOutline.SetStyle(Paint.Style.Stroke);
        _textOutline.StrokeWidth = 1f * _density;
        _textOutline.Color = Color.Argb(150, accent.R, accent.G, accent.B);
        _imageOutline.SetStyle(Paint.Style.Stroke);
        _imageOutline.StrokeWidth = 1.5f * _density;
        _imageOutline.Color = imageColour;
        _imageOutline.SetPathEffect(new DashPathEffect([6 * _density, 4 * _density], 0));
        _selectedOutline.SetStyle(Paint.Style.Stroke);
        _selectedOutline.StrokeWidth = 2.5f * _density;
        _selectedOutline.Color = accent;
        _selectedFill.Color = Color.Argb(40, accent.R, accent.G, accent.B);
        _handle.Color = accent;
        _handleRing.SetStyle(Paint.Style.Stroke);
        _handleRing.StrokeWidth = 2f * _density;
        _handleRing.Color = Color.White;
        _shadow.Color = Color.Argb(60, 0, 0, 0);
        _pinch = new ScaleGestureDetector(context, new Pinch(this));
        _gestures = new GestureDetector(context, new Gestures(this));
        _gestures.IsLongpressEnabled = true;
        InitText(accent);
    }

    /// <summary>A tap: the box under the finger (null when none) and the point (page as shown, points).</summary>
    public event Action<Box?, PointF>? Tapped;

    /// <summary>A long press on the page (not on the paragraph being edited, which selects a word itself): the box under the finger and the point.</summary>
    public event Action<Box?, PointF>? LongPressed;

    /// <summary>The selected box dragged by a distance (page as shown, points).</summary>
    public event Action<Box, float, float>? Moved;

    /// <summary>The selected picture resized to a new box (page as shown, points).</summary>
    public event Action<Box, RectF>? Resized;

    /// <summary>The page stopped zooming or moving: the part shown can be drawn again sharp (<see cref="VisibleArea"/>).</summary>
    public event Action? ViewSettled;

    /// <summary>The selected paragraph or picture (outlined strongly; it can be dragged).</summary>
    public Box? Current { get; private set; }

    /// <summary>Placing new text or a picture: taps report a point and nothing is selected by them.</summary>
    public bool Placing { get; set; }

    public IReadOnlyList<Box> Boxes => _boxes;

    /// <summary>How far the page is zoomed past fitting the view (1: it fits).</summary>
    public float Zoom => _zoom;

    /// <summary>Pixels per point of the page as it is shown now.</summary>
    public float PixelsPerPoint => Fit().Scale;

    /// <summary>Shows a page: its bitmap, its size as shown in points, and its boxes. The old bitmaps are recycled; the zoom stays when the page is the same size.</summary>
    public void SetPage(Bitmap page, float shownWidth, float shownHeight, IReadOnlyList<Box> boxes)
    {
        EndText();
        var old = _page;
        bool sameSize = Math.Abs(shownWidth - _shownWidth) < 0.5f && Math.Abs(shownHeight - _shownHeight) < 0.5f;
        _page = page;
        _shownWidth = Math.Max(1, shownWidth);
        _shownHeight = Math.Max(1, shownHeight);
        _boxes = boxes;
        Current = null;
        SetDetail(null, new RectF());
        if (!sameSize) ResetZoom();
        CancelDrag();
        Invalidate();
        if (old != null && !ReferenceEquals(old, page)) old.Recycle();
        if (_zoom > 1) PostSettled();
    }

    public void Select(Box? box)
    {
        Current = box;
        CancelDrag();
        Invalidate();
    }

    /// <summary>A sharp drawing of part of the page (points of the page as shown); null drops it. The old one is recycled.</summary>
    public void SetDetail(Bitmap? detail, RectF shown)
    {
        var old = _detail;
        _detail = detail;
        _detailShown = shown;
        if (old != null && !ReferenceEquals(old, detail)) old.Recycle();
        Invalidate();
    }

    /// <summary>The part of the page shown now (points of the page as shown), within the page.</summary>
    public RectF VisibleArea()
    {
        var f = Fit();
        var r = new RectF(-f.Left / f.Scale, -f.Top / f.Scale, (Width - f.Left) / f.Scale, (Height - f.Top) / f.Scale);
        return r.Intersect(0, 0, _shownWidth, _shownHeight) ? r : new RectF();
    }

    /// <summary>Releases the bitmaps (the screen closed).</summary>
    public void Release()
    {
        EndText();
        var old = _page;
        _page = null;
        _boxes = Array.Empty<Box>();
        Current = null;
        SetDetail(null, new RectF());
        old?.Recycle();
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>Pixels per point and the page's top-left corner in the view.</summary>
    private (float Scale, float Left, float Top) Fit()
    {
        float scale = FitScale() * _zoom;
        return (scale, (Width - _shownWidth * scale) / 2 + _panX, (Height - _shownHeight * scale) / 2 + _panY);
    }

    private float FitScale() => FitScale(Width, Height);

    private float FitScale(int width, int height)
    {
        float pad = 8 * _density;
        float w = Math.Max(1, width - 2 * pad), h = Math.Max(1, height - 2 * pad);
        return Math.Min(w / _shownWidth, h / _shownHeight);
    }

    private RectF ToView(RectF shown, (float Scale, float Left, float Top) f) =>
        new(f.Left + shown.Left * f.Scale, f.Top + shown.Top * f.Scale, f.Left + shown.Right * f.Scale, f.Top + shown.Bottom * f.Scale);

    private PointF ToView(double x, double y, (float Scale, float Left, float Top) f) => new((float)(f.Left + x * f.Scale), (float)(f.Top + y * f.Scale));

    private PointF ToShown(float x, float y, (float Scale, float Left, float Top) f) => new((x - f.Left) / f.Scale, (y - f.Top) / f.Scale);

    private void ResetZoom()
    {
        _zoom = 1;
        _panX = _panY = 0;
    }

    /// <summary>Zooms by <paramref name="factor"/> keeping the point of the view at (<paramref name="x"/>, <paramref name="y"/>) where it is.</summary>
    private void ZoomAbout(float x, float y, float factor)
    {
        var before = Fit();
        var p = ToShown(x, y, before);
        _zoom = Math.Clamp(_zoom * factor, 1, MaxZoom);
        float scale = FitScale() * _zoom;
        _panX = x - p.X * scale - (Width - _shownWidth * scale) / 2;
        _panY = y - p.Y * scale - (Height - _shownHeight * scale) / 2;
        ClampPan();
        Invalidate();
    }

    /// <summary>Zooms to <paramref name="zoom"/> with the point of the page <paramref name="shown"/> (points) at the view's point (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public void ZoomTo(float zoom, PointF shown, float x, float y)
    {
        _zoom = Math.Clamp(zoom, 1, MaxZoom);
        float scale = FitScale() * _zoom;
        _panX = x - shown.X * scale - (Width - _shownWidth * scale) / 2;
        _panY = y - shown.Y * scale - (Height - _shownHeight * scale) / 2;
        ClampPan();
        Invalidate();
        PostSettled();
    }

    private void PanBy(float dx, float dy)
    {
        _panX += dx;
        _panY += dy;
        ClampPan();
        Invalidate();
    }

    /// <summary>Keeps the zoomed page over the view (a page smaller than the view stays centred).</summary>
    private void ClampPan()
    {
        float scale = FitScale() * _zoom, pad = 8 * _density;
        float spareX = Math.Max(0, (_shownWidth * scale - Width) / 2 + pad), spareY = Math.Max(0, (_shownHeight * scale - Height) / 2 + pad);
        _panX = _shownWidth * scale + 2 * pad <= Width ? 0 : Math.Clamp(_panX, -spareX, spareX);
        _panY = _shownHeight * scale + 2 * pad <= Height ? 0 : Math.Clamp(_panY, -spareY, spareY);
    }

    /// <summary>Moves the page the least so that <paramref name="view"/> (view pixels) is inside the view, <paramref name="margin"/> from its edges where it fits.</summary>
    private void ScrollIntoView(RectF view, float margin)
    {
        float dx = 0, dy = 0;
        if (view.Width() + 2 * margin <= Width)
        {
            if (view.Left < margin) dx = margin - view.Left;
            else if (view.Right > Width - margin) dx = Width - margin - view.Right;
        }
        if (view.Height() + 2 * margin <= Height)
        {
            if (view.Top < margin) dy = margin - view.Top;
            else if (view.Bottom > Height - margin) dy = Height - margin - view.Bottom;
        }
        if (dx == 0 && dy == 0) return;
        PanBy(dx, dy);
        PostSettled();
    }

    private Java.Lang.IRunnable? _settled;

    /// <summary>Raises <see cref="ViewSettled"/> once the page has been still for a moment.</summary>
    private void PostSettled()
    {
        if (_settled != null) RemoveCallbacks(_settled);
        _settled = new Java.Lang.Runnable(() =>
        {
            _settled = null;
            ViewSettled?.Invoke();
        });
        PostDelayed(_settled, 200);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        if ((_edit != null || _zoom > 1) && oldw > 0 && oldh > 0)
        {
            // The keyboard came or went (or the window changed) while editing or zoomed: the page keeps its size on the screen, it does not shrink to fit above the keyboard.
            float before = FitScale(oldw, oldh) * _zoom;
            _zoom = Math.Clamp(before / FitScale(w, h), 1, MaxZoom);
            _panX -= (w - oldw) / 2f;
            _panY -= (h - oldh) / 2f;
        }
        ClampPan();
        // The keyboard came or went (or the device turned): the caret stays in sight.
        if (_edit != null) Post(() => KeepCaretInView());
        if (_zoom > 1) PostSettled();
    }

    /// <summary>The box under a point of the view: the smallest one within reach of the finger (the selected one first, to start a drag).</summary>
    private Box? HitTest(float x, float y, bool selectedFirst)
    {
        var f = Fit();
        float reach = 8 * _density;
        if (selectedFirst && Current != null)
        {
            var s = ToView(Current.Shown, f);
            s.Inset(-reach, -reach);
            if (s.Contains(x, y)) return Current;
        }
        Box? best = null;
        float bestArea = float.MaxValue;
        foreach (var box in _boxes)
        {
            var r = ToView(box.Shown, f);
            r.Inset(-reach, -reach);
            if (!r.Contains(x, y)) continue;
            float area = r.Width() * r.Height();
            if (area < bestArea)
            {
                best = box;
                bestArea = area;
            }
        }
        return best;
    }

    private bool NearHandle(float x, float y)
    {
        if (Current is not { Kind: PdfEditTarget.Image }) return false;
        var r = ToView(Current.Shown, Fit());
        float reach = 24 * _density; // a 48 dp target around the handle
        return Math.Abs(x - r.Right) <= reach && Math.Abs(y - r.Bottom) <= reach;
    }

    /// <summary>The selected picture's box after the resize drag so far (proportions kept, top-left fixed).</summary>
    private RectF ResizedBox(float dxPoints, float dyPoints)
    {
        var r = Current!.Shown;
        float w = Math.Max(1, r.Width()), h = Math.Max(1, r.Height());
        float factor = ((w + dxPoints) / w + (h + dyPoints) / h) / 2;
        factor = Math.Max(factor, Math.Max(8 / w, 8 / h)); // at least 8 points
        return new RectF(r.Left, r.Top, r.Left + w * factor, r.Top + h * factor);
    }

    private void CancelDrag()
    {
        _drag = DragKind.None;
        _dragging = false;
        _handleDrag = HandleKind.None;
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_page == null || _page.IsRecycled) return;
        var f = Fit();
        var dest = new RectF(f.Left, f.Top, f.Left + _shownWidth * f.Scale, f.Top + _shownHeight * f.Scale);
        canvas.DrawRect(dest.Left + 2 * _density, dest.Top + 2 * _density, dest.Right + 2 * _density, dest.Bottom + 2 * _density, _shadow);
        canvas.DrawBitmap(_page, null, dest, _pagePaint);
        if (_detail is { IsRecycled: false } detail && _zoom > 1) canvas.DrawBitmap(detail, null, ToView(_detailShown, f), _pagePaint);
        if (_edit != null)
        {
            DrawText(canvas, f);
            return;
        }
        foreach (var box in _boxes)
        {
            if (ReferenceEquals(box, Current)) continue;
            canvas.DrawRect(ToView(box.Shown, f), box.Kind == PdfEditTarget.Image ? _imageOutline : _textOutline);
        }
        if (Current is not { } selected) return;
        var r = ToView(selected.Shown, f);
        if (_dragging && _drag is DragKind.Move or DragKind.Resize)
        {
            float dx = (_lastX - _downX) / f.Scale, dy = (_lastY - _downY) / f.Scale;
            var moved = _drag == DragKind.Resize ? ResizedBox(dx, dy) : new RectF(selected.Shown.Left + dx, selected.Shown.Top + dy, selected.Shown.Right + dx, selected.Shown.Bottom + dy);
            canvas.DrawRect(r, _textOutline);
            r = ToView(moved, f);
        }
        canvas.DrawRect(r, _selectedFill);
        canvas.DrawRect(r, _selectedOutline);
        if (selected.Kind == PdfEditTarget.Image)
        {
            canvas.DrawCircle(r.Right, r.Bottom, 10 * _density, _handle);
            canvas.DrawCircle(r.Right, r.Bottom, 10 * _density, _handleRing);
        }
    }

    // ------------------------------------------------------------------ touch

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null || _page == null) return false;
        _pinch.OnTouchEvent(e);
        if (e.PointerCount > 1 || _pinch.IsInProgress)
        {
            // Two fingers: zoom (the pinch) and move the page (their middle), nothing else.
            float fx = 0, fy = 0;
            int up = e.ActionMasked == MotionEventActions.PointerUp ? e.ActionIndex : -1, n = 0;
            for (int i = 0; i < e.PointerCount; i++)
            {
                if (i == up) continue;
                fx += e.GetX(i);
                fy += e.GetY(i);
                n++;
            }
            if (n > 0)
            {
                fx /= n;
                fy /= n;
                if (_multiTouch && e.ActionMasked == MotionEventActions.Move) PanBy(fx - _focusX, fy - _focusY);
                _focusX = fx;
                _focusY = fy;
            }
            if (!_multiTouch)
            {
                _multiTouch = true;
                CancelDrag();
                HideActions();
                using var cancel = Cancelled(e);
                _gestures.OnTouchEvent(cancel);
                cancel.Recycle();
            }
            Parent?.RequestDisallowInterceptTouchEvent(true);
            return true;
        }
        if (_multiTouch)
        {
            // The last finger of a pinch: nothing more until it is lifted.
            if (e.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel)
            {
                _multiTouch = false;
                PostSettled();
            }
            return true;
        }
        if (_edit != null) return TextTouch(e);
        _gestures.OnTouchEvent(e);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _downX = _lastX = e.GetX();
                _downY = _lastY = e.GetY();
                _dragging = false;
                _longPressed = false;
                _drag = Placing || Current == null ? DragKind.Pan
                    : NearHandle(_downX, _downY) ? DragKind.Resize
                    : ReferenceEquals(HitTest(_downX, _downY, true), Current) ? DragKind.Move
                    : DragKind.Pan;
                Parent?.RequestDisallowInterceptTouchEvent(true);
                return true;
            case MotionEventActions.Move:
            {
                float x = e.GetX(), y = e.GetY();
                if (!_dragging && _drag != DragKind.None && Math.Abs(x - _downX) + Math.Abs(y - _downY) > _touchSlop) _dragging = true;
                if (_dragging && _drag == DragKind.Pan)
                {
                    PanBy(x - _lastX, y - _lastY);
                }
                _lastX = x;
                _lastY = y;
                if (_dragging) Invalidate();
                return true;
            }
            case MotionEventActions.Up:
            {
                _lastX = e.GetX();
                _lastY = e.GetY();
                var f = Fit();
                if (_dragging && _drag == DragKind.Pan)
                {
                    CancelDrag();
                    PostSettled();
                    return true;
                }
                if (_dragging && Current is { } selected)
                {
                    float dx = (_lastX - _downX) / f.Scale, dy = (_lastY - _downY) / f.Scale;
                    var drag = _drag;
                    CancelDrag();
                    Invalidate();
                    if (drag == DragKind.Resize) Resized?.Invoke(selected, ResizedBox(dx, dy));
                    else Moved?.Invoke(selected, dx, dy);
                    return true;
                }
                CancelDrag();
                if (!_longPressed && Math.Abs(_lastX - _downX) + Math.Abs(_lastY - _downY) <= _touchSlop * 2)
                {
                    var point = ToShown(_lastX, _lastY, f);
                    bool onPage = point.X >= 0 && point.Y >= 0 && point.X <= _shownWidth && point.Y <= _shownHeight;
                    if (Placing)
                    {
                        if (onPage) Tapped?.Invoke(null, point);
                    }
                    else
                    {
                        Tapped?.Invoke(HitTest(_lastX, _lastY, false), point);
                    }
                    PerformClick();
                }
                Invalidate();
                return true;
            }
            case MotionEventActions.Cancel:
                CancelDrag();
                Invalidate();
                return true;
        }
        return base.OnTouchEvent(e);
    }

    private bool _longPressed;

    /// <summary>A long press outside the paragraph being edited (or with none being edited).</summary>
    private void OnLongPress(float x, float y)
    {
        if (_page == null || Placing || _multiTouch || _handleDrag != HandleKind.None || (_dragging && _drag != DragKind.None)) return;
        if (_edit != null && TextLongPress(x, y)) return;
        _longPressed = true;
        CancelDrag();
        var box = HitTest(x, y, false);
        if (box == null) return;
        PerformHapticFeedback(FeedbackConstants.LongPress);
        LongPressed?.Invoke(box, ToShown(x, y, Fit()));
    }

    /// <summary>A copy of <paramref name="e"/> as a cancel (to end what a detector was following).</summary>
    private static MotionEvent Cancelled(MotionEvent e)
    {
        var cancel = MotionEvent.Obtain(e)!;
        cancel.Action = MotionEventActions.Cancel;
        return cancel;
    }

    public override bool PerformClick() => base.PerformClick();

    protected override void Dispose(bool disposing)
    {
        if (disposing) Release();
        base.Dispose(disposing);
    }

    private sealed class Pinch(ContentEditView view) : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        public override bool OnScale(ScaleGestureDetector detector)
        {
            view.ZoomAbout(detector.FocusX, detector.FocusY, detector.ScaleFactor);
            return true;
        }

        public override void OnScaleEnd(ScaleGestureDetector detector) => view.PostSettled();
    }

    private sealed class Gestures(ContentEditView view) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent e) => true;

        public override void OnLongPress(MotionEvent e) => view.OnLongPress(e.GetX(), e.GetY());

        public override bool OnDoubleTap(MotionEvent e) => view.TextDoubleTap(e.GetX(), e.GetY());
    }
}
