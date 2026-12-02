using PdfEngine.Geometry;
using PdfEngine.Vector.Editing;
using PdfViewer.Editing;
using PdfViewer.Web.Engine.Annotations;

namespace PdfViewer.Web.Engine;

/// <summary>A character to draw while its paragraph is edited, on the page as shown: its origin on the baseline (points from the top-left corner), the baseline's angle (clockwise, degrees), and its look.</summary>
public readonly record struct ViewerGlyph(string Text, double X, double Y, double Angle, TextLook Look);

/// <summary>
/// A paragraph of a page edited in a viewer, without any user interface: the shared
/// <see cref="ParagraphEditor"/>, the engine's layout of it after every change (one at a time, the
/// newest change winning), and what the page shows from that layout in points of the page as shown
/// (the viewer's overlay coordinates): the caret, the selection, the characters, the area the edit
/// covers, and the paragraphs and images the edited paragraph now reaches over. Ending it writes the
/// edit as one text edit of the document (<see cref="ViewerDocument.ApplyTextEditAsync"/>). The same
/// as the desktop app's paragraph session, for the browser viewer (and other hosts of the engine layer).
/// </summary>
/// <remarks>
/// Not thread-safe: one viewer uses it from its UI thread (the browser's only thread). Given that
/// thread's <see cref="SynchronizationContext"/> (an app with a UI thread and workers), the engine's
/// layouts and drawings run on workers and what they bring is applied on the UI thread through it.
/// </remarks>
public sealed class ViewerTextEdit : IDisposable
{
    private readonly ViewerDocument _doc;
    private readonly ViewerPageGeometry _geometry;
    private readonly PdfEditablePage _page;
    private readonly object _gate = new();
    private PreviewRequest? _wanted;
    private bool _running, _disposed;
    private TaskCompletionSource? _idle;
    private readonly SynchronizationContext? _ui;

    private sealed record PreviewRequest(PdfReplaceText Edit, int Version);

    /// <param name="paragraphs">The page's paragraphs and images as <see cref="ViewerDocument.ReadParagraphsAsync"/> read them, in revision <see cref="ViewerDocument.TextRevision"/>.</param>
    /// <param name="textId">The paragraph to edit.</param>
    /// <param name="uiContext">The UI thread's context, when the engine's work should run on workers (null: it runs where it is called, as in the browser).</param>
    public ViewerTextEdit(ViewerDocument document, PdfEditablePage paragraphs, int textId, ITextClipboard? clipboard = null, SynchronizationContext? uiContext = null)
    {
        _ui = uiContext;
        _doc = document ?? throw new ArgumentNullException(nameof(document));
        _page = paragraphs ?? throw new ArgumentNullException(nameof(paragraphs));
        Paragraph = paragraphs.Texts.FirstOrDefault(t => t.Id == textId) ?? throw new ArgumentOutOfRangeException(nameof(textId));
        _geometry = document.Geometry[paragraphs.PageNumber - 1];
        TextRevision = document.TextRevision;
        var look = new TextLook(Paragraph.FontFamily ?? Paragraph.FontName, Paragraph.FontSize, Paragraph.Bold, Paragraph.Italic, TextRgb.From(Paragraph.Color));
        Editor = new ParagraphEditor(Paragraph.Text, Paragraph.Runs, Paragraph.Alignment, look, clipboard, textId) { FindParagraph = FindParagraph };
        Editor.Changed += OnEditorChanged;
        EditBounds = Shown(Paragraph.Bounds);
        RequestLayout();
    }

    public ParagraphEditor Editor { get; }

    /// <summary>The paragraph the edit began on.</summary>
    public PdfEditableText Paragraph { get; }

    public int PageNumber => _page.PageNumber;

    /// <summary>The document's text revision the paragraphs were read in (<see cref="ViewerDocument.TextRevision"/>).</summary>
    public int TextRevision { get; }

    /// <summary>The paragraphs of the page the edit spans: the first, and those joined onto it.</summary>
    public IReadOnlyList<int> Covered => Editor.JoinedIds.Prepend(Editor.FrameId).ToList();

    /// <summary>Raised when what is drawn changed: the caret, the selection, the layout or the look at the caret.</summary>
    public event Action? Changed;

    /// <summary>The caret, from its bottom to its top, in points of the page as shown (null until there is a layout).</summary>
    public (double X1, double Y1, double X2, double Y2)? Caret { get; private set; }

    /// <summary>The selection: one area per line, four corners each (x, y pairs, points of the page as shown).</summary>
    public IReadOnlyList<double[]> Selection { get; private set; } = [];

    /// <summary>The characters where the layout puts them.</summary>
    public IReadOnlyList<ViewerGlyph> Glyphs { get; private set; } = [];

    /// <summary>What the edit covers: the paragraphs it spans as they were, and as they are laid out now.</summary>
    public ViewerRect EditBounds { get; private set; }

    /// <summary>The paragraph reaches past where it used to end.</summary>
    public bool Overflows { get; private set; }

    /// <summary>The page's paragraphs and images the edited paragraph now reaches over (it did not before), on the page as shown.</summary>
    public IReadOnlyList<ViewerRect> Overlapped { get; private set; } = [];

    /// <summary>Why the paragraph cannot be laid out, when it cannot (an exception's type name, never text).</summary>
    public string? Problem { get; private set; }

    /// <summary>Where the edited paragraph was last laid out, in user space.</summary>
    public PdfRect? LaidOut { get; private set; }

    /// <summary>The caret position nearest a point of the page as shown.</summary>
    public int HitTest(double x, double y)
    {
        var (ux, uy) = _geometry.ToUser(x, y);
        return Editor.HitTest(new PdfPoint(ux, uy));
    }

    /// <summary>
    /// The paragraph of <paramref name="page"/> at a point of the page as shown (a double-click), or the
    /// nearest within <paramref name="slack"/> points of it; null when none is there. A viewer finds the
    /// paragraph clicked this way again after a write changed the ids.
    /// </summary>
    public static PdfEditableText? ParagraphAt(PdfEditablePage page, ViewerPageGeometry geometry, double x, double y, double slack = 4)
    {
        ArgumentNullException.ThrowIfNull(page);
        PdfEditableText? best = null;
        double bestDistance = slack;
        foreach (var text in page.Texts)
        {
            var b = text.Bounds;
            var r = geometry.ToShown(ViewerBox.Normalized(b.X, b.Y, b.X + b.Width, b.Y + b.Height));
            double dx = Math.Max(0, Math.Max(r.X - x, x - (r.X + r.Width))), dy = Math.Max(0, Math.Max(r.Y - y, y - (r.Y + r.Height)));
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance <= bestDistance && (best == null || distance < bestDistance || r.Width * r.Height < Area(best)))
            {
                best = text;
                bestDistance = distance;
            }
        }
        return best;

        double Area(PdfEditableText t) => t.Bounds.Width * t.Bounds.Height;
    }

    /// <summary>The paragraph above or below one of the page that can be joined, as the editor asks.</summary>
    private ParagraphSource? FindParagraph(int id, bool below)
    {
        if (_disposed || _page.Texts.FirstOrDefault(t => t.Id == id) is not { } from) return null;
        var covered = Covered;
        var others = _page.Texts.Where(t => !covered.Contains(t.Id)).Select(t => new PlacedContent(t.Id, t.Bounds, t.AngleDegrees, true));
        if (ParagraphNeighbours.Find(new PlacedContent(from.Id, from.Bounds, from.AngleDegrees, true), others, below) is not int found) return null;
        var text = _page.Texts.First(t => t.Id == found);
        return new ParagraphSource(text.Id, text.Text, text.Runs, text.Alignment);
    }

    /// <summary>The caret at <paramref name="index"/> (a selection's end, for its handle), from its bottom to its top on the page as shown; null without a layout.</summary>
    public (double X1, double Y1, double X2, double Y2)? CaretAt(int index)
    {
        if (!Editor.HasLayout) return null;
        var stop = Editor.Layout!.Carets[Math.Clamp(index, 0, Editor.Text.Length)];
        var (bx, by) = Shown(stop.Bottom);
        var (tx, ty) = Shown(stop.Top);
        return (bx, by, tx, ty);
    }

    private ViewerRect Shown(PdfRect r) => _geometry.ToShown(ViewerBox.Normalized(r.X, r.Y, r.X + r.Width, r.Y + r.Height));

    private (double X, double Y) Shown(PdfPoint p) => _geometry.ToShown(p.X, p.Y);

    private void OnEditorChanged(object? sender, ParagraphChange change)
    {
        if (_disposed) return;
        if (change.HasFlag(ParagraphChange.Content)) RequestLayout();
        Update();
    }

    /// <summary>What is drawn, from the layout (kept as it was while the layout is of an earlier text).</summary>
    private void Update()
    {
        if (Editor.HasLayout)
        {
            var layout = Editor.Layout!;
            if (Editor.CaretLine() is { } caret)
            {
                var (bx, by) = Shown(caret.Bottom);
                var (tx, ty) = Shown(caret.Top);
                Caret = (bx, by, tx, ty);
            }
            Selection = Editor.SelectionAreas().Select(q =>
            {
                var (ax, ay) = Shown(q.A); var (bx, by) = Shown(q.B); var (cx, cy) = Shown(q.C); var (dx, dy) = Shown(q.D);
                return new[] { ax, ay, bx, by, cx, cy, dx, dy };
            }).ToList();
            Glyphs = Editor.Glyphs().Select(g =>
            {
                var (x, y) = Shown(g.Origin);
                double a = g.AngleDegrees * Math.PI / 180;
                var (x2, y2) = Shown(new PdfPoint(g.Origin.X + Math.Cos(a), g.Origin.Y + Math.Sin(a)));
                return new ViewerGlyph(g.Text, x, y, Math.Atan2(y2 - y, x2 - x) * 180 / Math.PI, g.Look);
            }).ToList();
            var covered = Covered;
            var spans = _page.Texts.Where(t => covered.Contains(t.Id)).Select(t => t.Bounds).Append(Paragraph.Bounds).ToList();
            var area = spans.Aggregate(Union);
            if (layout.Lines.Count > 0)
            {
                area = Union(area, layout.Bounds);
                LaidOut = layout.Bounds;
                // Reached over now, not before: the page's other paragraphs and its images.
                Overlapped = _page.Texts.Where(t => !covered.Contains(t.Id)).Select(t => t.Bounds)
                    .Concat(_page.Images.Select(i => i.Bounds))
                    .Where(b => ParagraphNeighbours.Overlap(layout.Bounds, b) && !spans.Any(s => ParagraphNeighbours.Overlap(s, b)))
                    .Select(Shown).ToList();
            }
            EditBounds = Shown(area);
            Overflows = layout.Overflows;
        }
        Changed?.Invoke();
    }

    private static PdfRect Union(PdfRect a, PdfRect b)
    {
        double x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y);
        return new PdfRect(x0, y0, Math.Max(a.X + a.Width, b.X + b.Width) - x0, Math.Max(a.Y + a.Height, b.Y + b.Height) - y0);
    }

    // ------------------------------------------------------------------ layout

    /// <summary>Asks for a layout of the paragraph as it is now; while one is made, the newest change waits and wins.</summary>
    private void RequestLayout()
    {
        var request = new PreviewRequest(Editor.ToLayoutEdit(PageNumber), Editor.Version);
        lock (_gate)
        {
            _wanted = request;
            if (_running) return;
            _running = true;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _ = RunLayoutsAsync();
    }

    private PreviewRequest? NextLayout()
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
            _running = false;
            idle = _idle;
            _idle = null;
        }
        idle?.TrySetResult();
        return null;
    }

    private async Task RunLayoutsAsync()
    {
        while (NextLayout() is { } request)
        {
            try
            {
                var preview = _ui == null
                    ? await _doc.PreviewTextAsync(request.Edit).ConfigureAwait(false)
                    : await Task.Run(() => _doc.PreviewTextAsync(request.Edit)).ConfigureAwait(false);
                OnUi(() =>
                {
                    Problem = null;
                    if (_disposed || preview.Text != Editor.Text) return; // a newer text's layout is coming
                    Editor.SetLayout(preview);
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Type names only, never document content.
                string problem = ex.GetType().Name;
                OnUi(() =>
                {
                    Problem = problem;
                    if (!_disposed) Changed?.Invoke();
                });
            }
        }
    }

    /// <summary>Runs <paramref name="apply"/> on the UI thread (here, without a UI context).</summary>
    private void OnUi(Action apply)
    {
        if (_ui == null) apply();
        else _ui.Post(_ => apply(), null);
    }

    /// <summary>Completes when no layout is being made.</summary>
    public Task WhenLaidOutAsync()
    {
        lock (_gate) return _idle?.Task ?? Task.CompletedTask;
    }

    // ------------------------------------------------------------------ live drawing and the edit

    /// <summary>
    /// The edited paragraph's area of the page drawn with the edit made, at <paramref name="scale"/>
    /// pixels per point (nothing recorded), and where it goes on the page as shown; null when there is
    /// nothing to draw (the paragraph is as the page has it). <see cref="Editor"/>'s
    /// <see cref="ParagraphEditor.Version"/> tells whether it is still of the edit as it is.
    /// </summary>
    public async Task<(ViewerBitmap Bitmap, ViewerRect Area, int Version)?> RenderLiveAsync(double scale, bool night, CancellationToken cancellationToken = default)
    {
        if (_disposed || !Editor.IsModified) return null;
        int version = Editor.Version;
        var edit = Editor.ToEdit(PageNumber);
        var page = _doc.Pages[PageNumber - 1];
        var (pw, ph) = PageTiles.PixelSize(page, scale);
        var r = EditBounds;
        int x0 = Math.Clamp((int)Math.Floor((r.X - 2) * scale), 0, pw), y0 = Math.Clamp((int)Math.Floor((r.Y - 2) * scale), 0, ph);
        int x1 = Math.Clamp((int)Math.Ceiling((r.X + r.Width + 2) * scale), 0, pw), y1 = Math.Clamp((int)Math.Ceiling((r.Y + r.Height + 2) * scale), 0, ph);
        if (x1 <= x0 || y1 <= y0) return null;
        var tile = new PageTile(0, 0, x0, y0, x1 - x0, y1 - y0);
        var bitmap = _ui == null
            ? await _doc.RenderTextEditAsync(edit, scale, tile, night, cancellationToken).ConfigureAwait(false)
            : await Task.Run(() => _doc.RenderTextEditAsync(edit, scale, tile, night, cancellationToken), cancellationToken).ConfigureAwait(false);
        return (bitmap, new ViewerRect(x0 / scale, y0 / scale, (x1 - x0) / scale, (y1 - y0) / scale), version);
    }

    /// <summary>
    /// Ends the edit and writes it (one text edit of the document); null when it changes nothing (an
    /// empty new paragraph, an undone change). Throws <see cref="InvalidOperationException"/> when the
    /// document cannot take it; the edit then goes on.
    /// </summary>
    public async Task<ViewerTextEditResult?> CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Editor.IsModified) return null;
        if (_doc.TextRevision != TextRevision) throw new InvalidOperationException("The document's text changed since this paragraph was read.");
        return await _doc.ApplyTextEditAsync(Editor.ToEdit(PageNumber), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends the session: no more layouts.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Editor.Changed -= OnEditorChanged;
    }
}
