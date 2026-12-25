using PdfEngine.Vector.Annotations;
using PdfEngine.Vector.Forms;

namespace PdfViewer.Web.Engine.Annotations;

/// <summary>
/// One line of an annotation list: the annotation, its reply level, what it is, the start of its
/// text, and its review status ("Accepted"; null for none).
/// </summary>
public sealed record ViewerAnnotationListItem(ViewerAnnotation Annotation, int Level, string Label, string Summary, string? Status = null);

/// <summary>What an XFDF import added, and how many of its annotations were left out (unreadable, off the document's pages or outside the limits).</summary>
public readonly record struct ViewerXfdfImport(int Added, int Skipped)
{
    private readonly IReadOnlyList<ViewerAnnotation>? _annotations;

    /// <summary>The annotations added, as the store keeps them.</summary>
    public IReadOnlyList<ViewerAnnotation> Annotations { get => _annotations ?? []; init => _annotations = value; }
}

/// <summary>
/// A shape's look: its fill (null: none), its dash (null: solid) and, for a line or connected
/// lines, its line endings (/LE names, ISO 32000-2 Table 179).
/// </summary>
public sealed record ViewerShapeStyle(string? Fill = null, IReadOnlyList<double>? Dash = null, string Start = "None", string End = "None")
{
    /// <summary>No fill, solid, no line endings.</summary>
    public static ViewerShapeStyle Plain { get; } = new();

    /// <summary>The style of an annotation (meaningful for a shape).</summary>
    public static ViewerShapeStyle Of(ViewerAnnotation a) => new(a.FillColor, a.Dash, a.StartEnding, a.EndEnding);

    /// <summary>The same style as <paramref name="other"/>.</summary>
    public bool SameAs(ViewerShapeStyle other) =>
        string.Equals(Fill, other.Fill, StringComparison.OrdinalIgnoreCase) && ViewerAnnotation.SameDash(Dash, other.Dash) && Start == other.Start && End == other.End;
}

/// <summary>How a viewer edits a document (<see cref="ViewerEditSession.StartAsync(ViewerDocument, ViewerEditOptions, CancellationToken)"/>).</summary>
public sealed record ViewerEditOptions
{
    /// <summary>The name written as the author of new annotations.</summary>
    public string Author { get; init; } = "";

    /// <summary>The document's own annotations are read, listed and may be changed; when false only the ones added are managed.</summary>
    public bool ReadFileAnnotations { get; init; } = true;

    /// <summary>The reader may fill the document's form fields (when the document allows it).</summary>
    public bool FillForms { get; init; } = true;

    /// <summary>Not null: nothing may change (no annotations, no form values), for this reason.</summary>
    public string? ReadOnlyReason { get; init; }
}

/// <summary>What writing the edits into the document did: written (pages must be drawn again), a value refused, or a failure.</summary>
public readonly record struct ViewerApplyResult(bool Written, string? Refused, string? Failed);

/// <summary>A save in flight: the bytes to write and the id that ends it (<see cref="ViewerEditSession.EndSave"/>).</summary>
public sealed record ViewerSave(int Id, byte[] Bytes);

/// <summary>A field that took no value from the host page, and why.</summary>
public readonly record struct ViewerFieldRefusal(string Name, string Reason);

/// <summary>
/// What <see cref="ViewerEditSession.SetFieldValues"/> did: the fields whose value changed, the
/// names the form has no fillable field for, and the values refused.
/// </summary>
public sealed record ViewerFieldUpdate(IReadOnlyList<string> Changed, IReadOnlyList<string> Unknown, IReadOnlyList<ViewerFieldRefusal> Refused);

/// <summary>
/// The reader's edits of one document, shared by the web viewer (and its embed SDK) and the Android
/// app: its annotations in a <see cref="ViewerAnnotationStore"/> with undo and redo, the form
/// values the reader set, and the rules for both. After each change the viewer calls
/// <see cref="ApplyAsync"/>, which has the engine write everything into the document
/// (<see cref="ViewerDocument.ApplyEditsAsync"/>, an incremental update of the file as opened), so
/// the pages drawn again are what a save writes (<see cref="Written"/> says when to draw them).
/// The rules: a read-only open (<see cref="ViewerEditOptions.ReadOnlyReason"/>) and the document's permissions and signatures decide whether
/// annotations and form values may change at all (<see cref="ViewerDocument.CanAnnotate"/>,
/// <see cref="ViewerDocument.CanFillForms"/>), read-only fields are never changed, a text is cut
/// to the field's /MaxLen, a choice must be one of the field's options, and the engine's format
/// and range rules (run without the document's JavaScript) may refuse a value.
/// </summary>
/// <remarks>Not thread-safe: one viewer uses it from its UI thread.</remarks>
public sealed class ViewerEditSession
{
    /// <summary>Longest value taken for a field without a /MaxLen.</summary>
    public const int MaxFieldValueLength = 10000;

    /// <summary>Most fields one call from the host page (setFieldValues, importFormData) sets.</summary>
    public const int MaxFieldChanges = 10000;

    /// <summary>A note's icon, in points of the shown page.</summary>
    public const double NoteSize = 20;

    /// <summary>The line width of a drawing.</summary>
    public const double InkWidth = 2;

    /// <summary>The line width of a rectangle, ellipse, line or arrow (the web viewer's).</summary>
    public const double ShapeWidth = 2;

    /// <summary>A drag shorter than this (points of the shown page) adds no shape: a rectangle or ellipse needs it both ways.</summary>
    public const double MinShapeSize = 4;

    /// <summary>The text size of a new text box.</summary>
    public const double FreeTextSize = 12;

    /// <summary>The widest a new text box is, in points of the shown page; its text wraps at this width.</summary>
    public const double FreeTextWidth = 220;

    private readonly Dictionary<string, IReadOnlyList<string>> _values = new(StringComparer.Ordinal);
    private readonly ViewerEditState _edits = new();
    // Text boxes whose size the reader dragged: their text wraps in that box, which a new text keeps.
    private readonly HashSet<string> _sizedByReader = new(StringComparer.Ordinal);
    private readonly ViewerEditOptions _options;
    private string? _lastField;
    private bool _noticeTaken, _applying;

    private ViewerEditSession(ViewerDocument document, ViewerAnnotationStore store, IReadOnlyList<ViewerFormWidget> widgets, ViewerEditOptions options, string? problem)
    {
        Document = document;
        Store = store;
        Widgets = widgets;
        Author = options.Author;
        _options = options;
        Problem = problem;
    }

    /// <summary>
    /// Starts editing <paramref name="document"/>: its own annotations (when they can be read) and,
    /// when the document allows form filling, its fillable fields.
    /// </summary>
    public static Task<ViewerEditSession> StartAsync(ViewerDocument document, string author = "", CancellationToken cancellationToken = default) =>
        StartAsync(document, new ViewerEditOptions { Author = author }, cancellationToken);

    /// <summary>
    /// Starts editing <paramref name="document"/> as <paramref name="options"/> say: its own
    /// annotations when they are read (and can be), and its fillable fields when the reader may fill them.
    /// </summary>
    public static async Task<ViewerEditSession> StartAsync(ViewerDocument document, ViewerEditOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<ViewerAnnotation> fromFile = [];
        string? problem = null;
        if (options.ReadFileAnnotations)
        {
            try
            {
                fromFile = await document.ReadAnnotationsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException and not OutOfMemoryException)
            {
                // Type names only, never document content; the annotations are still drawn, but not listed.
                problem = $"The document's annotations could not be read ({ex.GetType().Name}).";
            }
        }
        bool fill = options.FillForms && options.ReadOnlyReason == null && document.CanFillForms;
        var widgets = fill ? await document.GetFormWidgetsAsync(cancellationToken).ConfigureAwait(false) : [];
        return new ViewerEditSession(document, new ViewerAnnotationStore(document.Geometry, fromFile), widgets, options, problem);
    }

    /// <summary>
    /// A write of the edits into the document ended with the bytes changed: the pages must be drawn
    /// again. Raised on the thread that called <see cref="ApplyAsync"/> (a save's writes too).
    /// </summary>
    public event Action? Written;

    /// <summary>The document was opened for reading only (<see cref="ViewerEditOptions.ReadOnlyReason"/>).</summary>
    public bool ReadOnly => _options.ReadOnlyReason != null;

    /// <summary>Why nothing may change: read-only, the document's permissions or signatures; or the fallback.</summary>
    private string Restriction(string fallback) => _options.ReadOnlyReason ?? Document.EditRestriction ?? fallback;

    public ViewerDocument Document { get; }

    public ViewerAnnotationStore Store { get; }

    /// <summary>The widgets of the fillable fields with their current values (none when form filling is not allowed).</summary>
    public IReadOnlyList<ViewerFormWidget> Widgets { get; private set; }

    /// <summary>The name written as the author of new annotations.</summary>
    public string Author { get; set; }

    /// <summary>Why the document's annotations are not listed, or null.</summary>
    public string? Problem { get; }

    public bool CanAnnotate => !ReadOnly && Document.CanAnnotate;

    public bool CanFillForms => _options.FillForms && !ReadOnly && Document.CanFillForms;

    /// <summary>Why annotations may not change (read-only, the document's permissions or signatures), or null when they may.</summary>
    public string? AnnotateRestriction => CanAnnotate ? null : Restriction("This document does not allow annotations.");

    /// <summary>There are edits that no save has written.</summary>
    public bool IsDirty => _edits.IsDirty;

    /// <summary>Counts the edits (each change, undo and redo): a viewer that keeps the edits elsewhere tells by it whether they changed since.</summary>
    public int Version => _edits.EditVersion;

    /// <summary>The document's bytes have every edit.</summary>
    public bool IsCurrent => _edits.IsCurrent;

    /// <summary>A save is under way (<see cref="BeginSaveAsync"/> until <see cref="EndSave"/>).</summary>
    public bool IsSaving => _edits.Saving;

    public bool CanUndo => CanAnnotate && Store.CanUndo;

    public bool CanRedo => CanAnnotate && Store.CanRedo;

    /// <summary>The value the reader set for a field, or null when it is the document's.</summary>
    public IReadOnlyList<string>? ValueOf(string field) => _values.TryGetValue(field, out var v) ? v : null;

    /// <summary>
    /// What a signed document's reader is told at the first change (changes are a new revision),
    /// once per session; null otherwise.
    /// </summary>
    public string? TakeNotice()
    {
        if (_noticeTaken || _edits.EditVersion == 0 || Document.EditNotice is not { } notice) return null;
        _noticeTaken = true;
        return notice;
    }

    // ------------------------------------------------------------------ form fields

    /// <summary>The topmost widget at a point of the shown page, or null.</summary>
    public ViewerFormWidget? WidgetAt(int page, ViewerPoint point)
    {
        for (int i = Widgets.Count - 1; i >= 0; i--)
        {
            var w = Widgets[i];
            if (w.Page == page && Contains(w.Rect, point, 0)) return w;
        }
        return null;
    }

    /// <summary>
    /// The values a field takes from <paramref name="values"/>, or null with the reason when it
    /// takes none: a text is cut to /MaxLen (and a single-line text loses its line breaks), a
    /// check box or radio button takes its own state or Off, a choice one of its options.
    /// </summary>
    public static IReadOnlyList<string>? Normalize(ViewerFormWidget widget, IReadOnlyList<string> values, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(widget);
        ArgumentNullException.ThrowIfNull(values);
        refusal = null;
        if (widget.ReadOnly)
        {
            refusal = "This field is read-only.";
            return null;
        }
        int max = widget.MaxLength > 0 ? Math.Min(widget.MaxLength, MaxFieldValueLength) : MaxFieldValueLength;
        string Cut(string s) => s.Length > max ? s[..max] : s;
        var exports = widget.Options.Select(o => o.Export).ToHashSet(StringComparer.Ordinal);
        switch (widget.Kind)
        {
            case ViewerFormKind.Text:
            {
                string text = values.Count > 0 ? values[0] : "";
                if (!widget.Multiline) text = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
                return [Cut(text)];
            }
            case ViewerFormKind.CheckBox or ViewerFormKind.Radio:
            {
                string on = widget.OnState ?? "Yes";
                if (values.Count == 1 && (values[0] == on || values[0] == "Off")) return [values[0]];
                refusal = "That is not a state of this field.";
                return null;
            }
            case ViewerFormKind.ComboBox:
            {
                if (values.Count != 1)
                {
                    refusal = "This field takes one choice.";
                    return null;
                }
                if (widget.Editable) return [Cut(values[0])];
                if (exports.Contains(values[0])) return [values[0]];
                refusal = "Choose one of the field's options.";
                return null;
            }
            default:
            {
                var chosen = values.Distinct(StringComparer.Ordinal).ToList();
                if (chosen.Count > 1 && !widget.MultiSelect)
                {
                    refusal = "This field takes one choice.";
                    return null;
                }
                if (chosen.Any(v => !exports.Contains(v)))
                {
                    refusal = "Choose one of the field's options.";
                    return null;
                }
                return chosen;
            }
        }
    }

    /// <summary>
    /// The reader set a field: true when the value changed (then <see cref="ApplyAsync"/> writes
    /// it). False with <paramref name="refusal"/> when the document, the field or the value does
    /// not allow it; false without one when nothing changed.
    /// </summary>
    public bool SetFieldValue(ViewerFormWidget widget, IReadOnlyList<string> values, out string? refusal)
    {
        if (!CanFillForms)
        {
            refusal = Restriction("This document does not allow form filling.");
            return false;
        }
        if (Normalize(widget, values, out refusal) is not { } taken) return false;
        var known = ValueOf(widget.Name) ?? widget.Values;
        if (known.SequenceEqual(taken, StringComparer.Ordinal)) return false;
        _values[widget.Name] = taken;
        _lastField = widget.Name;
        _edits.Edit();
        return true;
    }

    /// <summary>
    /// Sets several fields at once for the host page (setFieldValues, importFormData), each value
    /// checked as when the reader sets it (<see cref="Normalize"/>); a name given twice takes its
    /// last value. With <paramref name="strict"/>, a name the form has no fillable field for, or a
    /// value refused, refuses the whole call (<see cref="ViewerAnnotationException"/>, nothing
    /// changes); without it, those are left out and reported. Then <see cref="ApplyAsync"/> writes
    /// the values, and the engine runs the form's calculations and validations.
    /// </summary>
    public ViewerFieldUpdate SetFieldValues(IReadOnlyList<(string Name, IReadOnlyList<string> Values)> values, bool strict)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!CanFillForms) throw new ViewerAnnotationException(Restriction("This document does not allow form filling."));
        if (values.Count > MaxFieldChanges) throw new ViewerAnnotationException($"At most {MaxFieldChanges} fields can be set at once.");
        var byName = Widgets.ToLookup(w => w.Name, StringComparer.Ordinal);
        var last = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var (name, v) in values)
        {
            if (!last.ContainsKey(name)) order.Add(name);
            last[name] = v;
        }
        var taken = new List<(string Name, IReadOnlyList<string> Values)>();
        var unknown = new List<string>();
        var refused = new List<ViewerFieldRefusal>();
        foreach (string name in order)
        {
            var v = last[name];
            if (!byName.Contains(name))
            {
                unknown.Add(name);
                continue;
            }
            // A check box or radio button's widgets each have their own state: the one named is checked against.
            var widget = byName[name].FirstOrDefault(w => w.OnState != null && v.Count == 1 && w.OnState == v[0]) ?? byName[name].First();
            if (Normalize(widget, v, out var why) is { } t) taken.Add((name, t));
            else refused.Add(new ViewerFieldRefusal(name, why ?? "That value is not accepted."));
        }
        if (strict && unknown.Count > 0)
            throw new ViewerAnnotationException($"The form has no fillable field named \"{Summary(unknown[0])}\".");
        if (strict && refused.Count > 0)
            throw new ViewerAnnotationException($"{Summary(refused[0].Name)}: {refused[0].Reason}");
        var changed = new List<string>();
        foreach (var (name, t) in taken)
        {
            if ((ValueOf(name) ?? byName[name].First().Values).SequenceEqual(t, StringComparer.Ordinal)) continue;
            _values[name] = t;
            changed.Add(name);
        }
        if (changed.Count > 0)
        {
            // Only one field changed: a value the engine cannot write is that field's, and is undone alone.
            _lastField = changed.Count == 1 ? changed[0] : null;
            _edits.Edit();
        }
        return new ViewerFieldUpdate(changed, unknown, refused);
    }

    /// <summary>
    /// A form reset (resetForm): every fillable field, or those of <paramref name="names"/>, that is
    /// not read-only goes back to its default (/DV), or empty / off when it has none, as a
    /// reset-form action does without its script. Refused when a name is not a fillable field.
    /// Returns the fields whose value changed; then <see cref="ApplyAsync"/> writes them.
    /// </summary>
    public IReadOnlyList<string> ResetFields(IReadOnlyCollection<string>? names = null)
    {
        if (!CanFillForms) throw new ViewerAnnotationException(Restriction("This document does not allow form filling."));
        var groups = Widgets.GroupBy(w => w.Name, StringComparer.Ordinal).ToList();
        if (names != null && names.FirstOrDefault(n => !groups.Any(g => g.Key == n)) is { } missing)
            throw new ViewerAnnotationException($"The form has no fillable field named \"{Summary(missing)}\".");
        var changed = new List<string>();
        foreach (var g in groups)
        {
            if (names != null && !names.Contains(g.Key)) continue;
            var w = g.First();
            if (w.ReadOnly) continue;
            string dv = w.DefaultValue;
            IReadOnlyList<string> target = w.Kind switch
            {
                ViewerFormKind.CheckBox or ViewerFormKind.Radio =>
                    [g.Any(x => x.OnState == dv) ? dv : w.Kind == ViewerFormKind.CheckBox && dv.Length > 0 && dv != "Off" ? w.OnState ?? "Yes" : "Off"],
                ViewerFormKind.ListBox => dv.Length > 0 ? [dv] : [],
                _ => [dv],
            };
            if ((ValueOf(g.Key) ?? w.Values).SequenceEqual(target, StringComparer.Ordinal)) continue;
            _values[g.Key] = target;
            changed.Add(g.Key);
        }
        if (changed.Count > 0)
        {
            _lastField = changed.Count == 1 ? changed[0] : null;
            _edits.Edit();
        }
        return changed;
    }

    // ------------------------------------------------------------------ annotations

    /// <summary>
    /// The topmost annotation (not a reply) within <paramref name="slack"/> points of a point of the
    /// shown page; the smallest when several cover it. With <paramref name="minNoteSize"/>, a sticky
    /// note's tap target is grown around its centre to at least that many points square (then the
    /// slack is added), for a touch screen; its box in the PDF does not change. Among notes found
    /// only through that larger target the nearest one wins (the topmost when two are as near); it
    /// wins over an annotation under the finger only when it is the smaller (by its own box) and that
    /// annotation is not a note itself, so a small neighbour keeps its taps and a tap on one note's
    /// icon is never taken by the next note.
    /// </summary>
    public ViewerAnnotation? AnnotationAt(int page, ViewerPoint point, double slack, double minNoteSize = 0)
    {
        if (page < 1 || page > Document.Geometry.Count) return null;
        var g = Document.Geometry[page - 1];
        ViewerAnnotation? best = null, nearNote = null;
        double bestArea = double.MaxValue, nearDistance = double.MaxValue, nearArea = 0;
        foreach (var a in Store.Current)
        {
            if (a.Page != page || a.Kind == ViewerAnnotationKind.Reply) continue;
            var r = g.ToShown(a.Box);
            if (Contains(r, point, slack))
            {
                double area = r.Width * r.Height;
                if (area <= bestArea)
                {
                    best = a;
                    bestArea = area;
                }
            }
            else if (a.Kind == ViewerAnnotationKind.Note && minNoteSize > 0 && Contains(GrowTo(r, minNoteSize), point, slack))
            {
                double dx = Math.Max(0, Math.Max(r.X - point.X, point.X - (r.X + r.Width)));
                double dy = Math.Max(0, Math.Max(r.Y - point.Y, point.Y - (r.Y + r.Height)));
                double distance = dx * dx + dy * dy;
                if (distance <= nearDistance)
                {
                    nearNote = a;
                    nearDistance = distance;
                    nearArea = r.Width * r.Height;
                }
            }
        }
        if (nearNote == null || best is { Kind: ViewerAnnotationKind.Note }) return best;
        return best == null || nearArea < bestArea ? nearNote : best;
    }

    /// <summary>A rectangle grown around its centre to at least <paramref name="size"/> wide and high (a smaller one is unchanged).</summary>
    private static ViewerRect GrowTo(ViewerRect r, double size)
    {
        double w = Math.Max(r.Width, size), h = Math.Max(r.Height, size);
        return new ViewerRect(r.X - (w - r.Width) / 2, r.Y - (h - r.Height) / 2, w, h);
    }

    private ViewerAnnotation New(ViewerAnnotationKind kind, int page, ViewerBox box, string? color)
    {
        var now = DateTimeOffset.UtcNow;
        return new ViewerAnnotation
        {
            Id = ViewerAnnotationStore.NewId(),
            Page = page,
            Kind = kind,
            Box = box,
            Color = color ?? ViewerAnnotationPdf.DefaultColor(kind),
            Author = Author,
            Created = now,
            Modified = now,
            StrokeWidth = kind switch
            {
                ViewerAnnotationKind.Ink => InkWidth,
                ViewerAnnotationKind.Square or ViewerAnnotationKind.Circle or ViewerAnnotationKind.Line
                    or ViewerAnnotationKind.Polygon or ViewerAnnotationKind.PolyLine => ShapeWidth,
                ViewerAnnotationKind.FreeText => 0,
                _ => 1,
            },
            FontSize = kind == ViewerAnnotationKind.FreeText ? FreeTextSize : 12,
        };
    }

    private ViewerPageGeometry Geometry(int page) =>
        page >= 1 && page <= Document.Geometry.Count ? Document.Geometry[page - 1] : throw new ViewerAnnotationException($"There is no page {page}.");

    /// <summary>A sticky note at a point of the shown page (its icon kept on the page), with its text; without a colour, the default one.</summary>
    public ViewerAnnotation AddNote(int page, ViewerPoint at, string text, string? color = null)
    {
        var g = Geometry(page);
        double x = Math.Clamp(at.X, 0, Math.Max(0, g.ShownWidth - NoteSize)), y = Math.Clamp(at.Y, 0, Math.Max(0, g.ShownHeight - NoteSize));
        var a = New(ViewerAnnotationKind.Note, page, ClampBox(g.ToUser(new ViewerRect(x, y, NoteSize, NoteSize)), g), color) with { Contents = Clip(text) };
        return Add(a);
    }

    /// <summary>
    /// A freehand drawing from a stroke of shown-page points; points closer than 0.75 point to the
    /// last one kept are dropped. Null when the stroke is too short to keep.
    /// </summary>
    public ViewerAnnotation? AddInk(int page, IReadOnlyList<ViewerPoint> stroke, string? color = null)
    {
        var g = Geometry(page);
        var user = new List<double>();
        ViewerPoint? last = null;
        foreach (var p in stroke)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
            var s = new ViewerPoint(Math.Clamp(p.X, 0, g.ShownWidth), Math.Clamp(p.Y, 0, g.ShownHeight));
            if (last is { } l && Math.Abs(s.X - l.X) + Math.Abs(s.Y - l.Y) < 0.75) continue;
            if (user.Count / 2 >= ViewerAnnotationStore.MaxInkPointsPerStroke) break;
            last = s;
            var (ux, uy) = g.ToUser(s.X, s.Y);
            user.Add(ux);
            user.Add(uy);
        }
        if (user.Count < 4) return null;
        var ink = New(ViewerAnnotationKind.Ink, page, default, color);
        return Add(ink with { InkList = [user.ToArray()], Box = ClampBox(ViewerBox.Around(user, ink.StrokeWidth / 2 + 1), g) });
    }

    /// <summary>
    /// A rectangle or ellipse dragged from <paramref name="from"/> to <paramref name="to"/>
    /// (shown-page points, kept on the page). Null when the drag is shorter than
    /// <see cref="MinShapeSize"/> across or down.
    /// </summary>
    public ViewerAnnotation? AddShape(ViewerAnnotationKind kind, int page, ViewerPoint from, ViewerPoint to, string? color = null, ViewerShapeStyle? style = null)
    {
        if (kind is not (ViewerAnnotationKind.Square or ViewerAnnotationKind.Circle)) throw new ArgumentOutOfRangeException(nameof(kind));
        var g = Geometry(page);
        if (!Finite(from) || !Finite(to)) return null;
        var (a, b) = (OnPage(from, g), OnPage(to, g));
        var rect = new ViewerRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        if (rect.Width < MinShapeSize || rect.Height < MinShapeSize) return null;
        var s = style ?? ViewerShapeStyle.Plain;
        // A rectangle or ellipse has no line endings.
        return Add(New(kind, page, ClampBox(g.ToUser(rect), g), color) with { FillColor = s.Fill, Dash = s.Dash });
    }

    /// <summary>
    /// A line (with an open arrowhead at its end when <paramref name="arrow"/>: /LE [/None /OpenArrow])
    /// dragged from <paramref name="from"/> to <paramref name="to"/> (shown-page points, kept on the
    /// page). Null when it is shorter than <see cref="MinShapeSize"/>.
    /// </summary>
    public ViewerAnnotation? AddLine(int page, ViewerPoint from, ViewerPoint to, bool arrow, string? color = null) =>
        AddLine(page, from, to, new ViewerShapeStyle(End: arrow ? "OpenArrow" : "None"), color);

    /// <summary>
    /// A line with the style of <paramref name="style"/> (its fill is the inside of closed endings, /IC),
    /// dragged from <paramref name="from"/> to <paramref name="to"/> (shown-page points, kept on the
    /// page). Null when it is shorter than <see cref="MinShapeSize"/>.
    /// </summary>
    public ViewerAnnotation? AddLine(int page, ViewerPoint from, ViewerPoint to, ViewerShapeStyle style, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        var g = Geometry(page);
        if (!Finite(from) || !Finite(to)) return null;
        var (a, b) = (OnPage(from, g), OnPage(to, g));
        if (Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) < MinShapeSize) return null;
        var (x1, y1) = g.ToUser(a.X, a.Y);
        var (x2, y2) = g.ToUser(b.X, b.Y);
        double[] points = [x1, y1, x2, y2];
        var line = New(ViewerAnnotationKind.Line, page, default, color) with { Vertices = points, FillColor = style.Fill, Dash = style.Dash, StartEnding = style.Start, EndEnding = style.End };
        return Add(line with { Box = ClampBox(ViewerBox.Around(points, ViewerAnnotationStore.ShapeMargin(line.StrokeWidth, line.StartEnding, line.EndEnding)), g) });
    }

    /// <summary>
    /// A polygon or connected lines through <paramref name="points"/> (shown-page points, kept on
    /// the page; a point within two points of the one before is dropped, as a double-click gives its
    /// point twice). A polygon needs three points, connected lines two; null with fewer. Both take
    /// the fill and dash of <paramref name="style"/>; connected lines its line endings too.
    /// </summary>
    public ViewerAnnotation? AddPolyline(ViewerAnnotationKind kind, int page, IReadOnlyList<ViewerPoint> points, ViewerShapeStyle? style = null, string? color = null)
    {
        if (kind is not (ViewerAnnotationKind.Polygon or ViewerAnnotationKind.PolyLine)) throw new ArgumentOutOfRangeException(nameof(kind));
        ArgumentNullException.ThrowIfNull(points);
        var g = Geometry(page);
        var s = style ?? ViewerShapeStyle.Plain;
        var user = new List<double>();
        ViewerPoint? last = null;
        foreach (var p in points)
        {
            if (!Finite(p)) continue;
            if (user.Count >= 2 * ViewerAnnotationStore.MaxVertices) break;
            var q = OnPage(p, g);
            if (last is { } l && Math.Abs(q.X - l.X) + Math.Abs(q.Y - l.Y) < 2) continue;
            last = q;
            var (ux, uy) = g.ToUser(q.X, q.Y);
            user.Add(ux);
            user.Add(uy);
        }
        if (user.Count / 2 < (kind == ViewerAnnotationKind.Polygon ? 3 : 2)) return null;
        bool polygon = kind == ViewerAnnotationKind.Polygon;
        var shape = New(kind, page, default, color) with
        {
            Vertices = user.ToArray(),
            FillColor = s.Fill,
            Dash = s.Dash,
            StartEnding = polygon ? "None" : s.Start,
            EndEnding = polygon ? "None" : s.End,
        };
        return Add(shape with { Box = ClampBox(ViewerBox.Around(user, ViewerAnnotationStore.ShapeMargin(shape.StrokeWidth, shape.StartEnding, shape.EndEnding)), g) });
    }

    /// <summary>
    /// A measurement through <paramref name="points"/> (shown-page points, kept on the page), as the
    /// desktop viewer and Acrobat write one: a Line (two points, open arrows at both ends, the result
    /// as its caption), a PolyLine (perimeter) or a Polygon (area) with <paramref name="measure"/> as
    /// its /Measure, its /IT, and the result as its comment; drawn in <paramref name="color"/>
    /// (measurement blue by default), 1 point wide. Moving one of its points measures it again.
    /// Null with too few points (two, or three for an area).
    /// </summary>
    public ViewerAnnotation? AddMeasurement(PdfMeasurementKind kind, int page, IReadOnlyList<ViewerPoint> points, PdfMeasure measure, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(measure);
        var g = Geometry(page);
        var user = new List<PdfEngine.Geometry.PdfPoint>();
        foreach (var p in points)
        {
            if (!Finite(p)) continue;
            if (user.Count >= ViewerAnnotationStore.MaxVertices) break;
            var (ux, uy) = g.ToUser(OnPage(p, g).X, OnPage(p, g).Y);
            if (user.Count > 0 && Math.Abs(ux - user[^1].X) + Math.Abs(uy - user[^1].Y) < 0.5) continue;
            user.Add(new PdfEngine.Geometry.PdfPoint(ux, uy));
        }
        if (kind == PdfMeasurementKind.Distance && user.Count >= 2) user = [user[0], user[^1]];
        if (user.Count < (kind == PdfMeasurementKind.Area ? 3 : 2)) return null;
        string label = PdfMeasurements.Label(kind, user, measure);
        var r = PdfMeasurements.Bounds(kind, user, label, 1);
        var shapeKind = kind switch
        {
            PdfMeasurementKind.Distance => ViewerAnnotationKind.Line,
            PdfMeasurementKind.Perimeter => ViewerAnnotationKind.PolyLine,
            _ => ViewerAnnotationKind.Polygon,
        };
        bool distance = kind == PdfMeasurementKind.Distance;
        var shape = New(shapeKind, page, default, color ?? MeasurementColor) with
        {
            Vertices = user.SelectMany(p => new[] { p.X, p.Y }).ToArray(),
            StrokeWidth = 1,
            StartEnding = distance ? "OpenArrow" : "None",
            EndEnding = distance ? "OpenArrow" : "None",
            Contents = label,
            IsMeasurement = true,
            Measure = measure,
        };
        return Add(shape with { Box = ClampBox(new ViewerBox(r.X, r.Y, r.Right, r.Bottom), g) });
    }

    /// <summary>The colour of a new measurement: the blue Acrobat and the desktop viewer use.</summary>
    public const string MeasurementColor = "#0033CC";

    /// <summary>
    /// A text box with its top-left corner at a point of the shown page: black <see cref="FreeTextSize"/>
    /// point text, at most <see cref="FreeTextWidth"/> wide and as tall as its text, kept on the page.
    /// Null when the text is empty or only spaces.
    /// </summary>
    public ViewerAnnotation? AddFreeText(int page, ViewerPoint at, string text, string? color = null)
    {
        var g = Geometry(page);
        text = Clip(text);
        if (string.IsNullOrWhiteSpace(text) || !Finite(at)) return null;
        var a = New(ViewerAnnotationKind.FreeText, page, default, color) with { Contents = text };
        return Add(a with { Box = FreeTextBox(g, OnPage(at, g), text, a.FontSize) });
    }

    /// <summary>The size of a text box placed with a click (not dragged), in points of the shown page.</summary>
    public const double TextBoxWidth = 200, TextBoxHeight = 40;

    /// <summary>
    /// An empty text box for the reader to type into (<see cref="SetContents"/>), in the box dragged
    /// from <paramref name="from"/> to <paramref name="to"/> (shown-page points, kept on the page).
    /// A drag smaller than 24 by 12 points is a click: the box is <see cref="TextBoxWidth"/> by
    /// <see cref="TextBoxHeight"/> from there. Its text wraps in the box, which keeps its size.
    /// Delete it when the reader leaves it empty: a text box needs text.
    /// </summary>
    public ViewerAnnotation? AddTextBox(int page, ViewerPoint from, ViewerPoint to, string? color = null)
    {
        var g = Geometry(page);
        if (!Finite(from) || !Finite(to)) return null;
        var (a, b) = (OnPage(from, g), OnPage(to, g));
        var rect = new ViewerRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        if (rect.Width < 24 || rect.Height < 12)
        {
            double w = Math.Min(TextBoxWidth, g.ShownWidth), h = Math.Min(TextBoxHeight, g.ShownHeight);
            rect = new ViewerRect(Math.Clamp(a.X, 0, g.ShownWidth - w), Math.Clamp(a.Y, 0, g.ShownHeight - h), w, h);
        }
        var added = Add(New(ViewerAnnotationKind.FreeText, page, ClampBox(g.ToUser(rect), g), color));
        _sizedByReader.Add(added.Id);
        return added;
    }

    /// <summary>The line width of a callout's text box border and line.</summary>
    public const double CalloutWidth = 1;

    /// <summary>
    /// A callout: a text box with a line to the spot it points to, as one undo step. The line starts
    /// at <paramref name="anchor"/> (a point of the shown page, which must be on the page) with an
    /// open arrow, and goes to the side of the box that faces it, with a knee
    /// (<see cref="ViewerCallout.Leader"/>). <paramref name="box"/> is the text box on the shown page,
    /// moved onto the page when it reaches past an edge. A box smaller than 24 by 12 points is a
    /// click at its top-left corner: the box is then as wide as a text box and as tall as
    /// <paramref name="text"/> (<see cref="TextBoxWidth"/> by <see cref="TextBoxHeight"/> while it is
    /// empty). Its text follows the text box rules: a character without a font on this device is
    /// refused, and an empty callout is for the reader to type into (delete it when they leave it
    /// empty). Refused when a number is not finite or the anchor is off the page.
    /// </summary>
    public ViewerAnnotation AddCallout(int page, ViewerPoint anchor, ViewerRect box, string text, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var g = Geometry(page);
        if (!Finite(anchor) || !double.IsFinite(box.X) || !double.IsFinite(box.Y) || !double.IsFinite(box.Width) || !double.IsFinite(box.Height))
            throw new ViewerAnnotationException("A callout needs a point on the page and a place for its text.");
        if (anchor.X < 0 || anchor.Y < 0 || anchor.X > g.ShownWidth || anchor.Y > g.ShownHeight)
            throw new ViewerAnnotationException("The spot a callout points to must be on the page.");
        text = Clip(text);
        var a = New(ViewerAnnotationKind.FreeText, page, default, color) with
        {
            Contents = text,
            StrokeWidth = CalloutWidth,
            StartEnding = ViewerCallout.DefaultEnding,
        };
        var r = new ViewerRect(Math.Min(box.X, box.X + box.Width), Math.Min(box.Y, box.Y + box.Height), Math.Abs(box.Width), Math.Abs(box.Height));
        bool sized = r.Width >= 24 && r.Height >= 12;
        ViewerBox user;
        if (!sized && !string.IsNullOrWhiteSpace(text))
        {
            user = FreeTextBox(g, OnPage(new ViewerPoint(r.X, r.Y), g), text, a.FontSize, CalloutWidth);
        }
        else
        {
            if (!sized) r = new ViewerRect(r.X, r.Y, TextBoxWidth, TextBoxHeight);
            double w = Math.Min(r.Width, g.ShownWidth), h = Math.Min(r.Height, g.ShownHeight);
            r = new ViewerRect(Math.Clamp(r.X, 0, g.ShownWidth - w), Math.Clamp(r.Y, 0, g.ShownHeight - h), w, h);
            if (text.Length > 0) MeasureText(text, a.FontSize, Math.Max(r.Width, 1), CalloutWidth); // only the fonts are checked
            user = ClampBox(g.ToUser(r), g);
        }
        var (ax, ay) = g.ToUser(anchor.X, anchor.Y);
        var added = Add(a with { Box = user, Callout = ViewerCallout.Leader(g, user, ax, ay) });
        if (sized || string.IsNullOrWhiteSpace(text)) _sizedByReader.Add(added.Id);
        return added;
    }

    /// <summary>
    /// Moves the spot a callout points to (its anchor) to a point of the shown page, as one undo
    /// step: the knee and the end at the box are laid out again. False when it is the same point;
    /// refused when the point is not finite or off the page, or the annotation is not a callout.
    /// </summary>
    public bool MoveCalloutAnchor(string id, ViewerPoint to)
    {
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (!a.IsCallout) throw new ViewerAnnotationException("Only a callout has a point to move.");
        var g = Geometry(a.Page);
        if (!Finite(to) || to.X < 0 || to.Y < 0 || to.X > g.ShownWidth || to.Y > g.ShownHeight)
            throw new ViewerAnnotationException("The spot a callout points to must be on the page.");
        var (x, y) = g.ToUser(to.X, to.Y);
        if (Math.Abs(x - a.Callout[0]) < 1e-6 && Math.Abs(y - a.Callout[1]) < 1e-6) return false;
        // A file's line 0 wide is not drawn: once the reader moves it, it is drawn (1 point).
        Store.Update(a with
        {
            Callout = ViewerCallout.Leader(g, a.Box, x, y),
            StrokeWidth = a.StrokeWidth > 0 ? a.StrokeWidth : CalloutWidth,
            Modified = DateTimeOffset.UtcNow,
        });
        _edits.Edit();
        return true;
    }

    /// <summary>
    /// Most points a selected line, polygon or polyline shows a handle on. A shape with more (a
    /// file's traced outline) is moved as a whole only: hundreds of handles would cover it.
    /// </summary>
    public const int MaxVertexHandles = 100;

    /// <summary>True when the annotation shows a handle on each of its points (a line, polygon or polyline, a measurement too).</summary>
    public static bool HasVertexHandles(ViewerAnnotation a) =>
        a.HasVertices && a.Vertices.Count / 2 is >= 2 and <= MaxVertexHandles;

    /// <summary>
    /// Moves point <paramref name="index"/> (counted from 0) of a line, arrow, polygon or connected
    /// lines, a measurement too, to a point of the shown page (kept on the page), as one undo step;
    /// the other points stay, the box is fitted again and a measurement shows its new result
    /// (<see cref="ViewerAnnotationStore.MoveVertex"/>). False when the point does not move, or when a
    /// line would become shorter than <see cref="MinShapeSize"/>. Refused for another type, an index
    /// that is not one of its points, or a point that is not finite.
    /// </summary>
    public bool MoveVertex(string id, int index, ViewerPoint to)
    {
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (!a.HasVertices) throw new ViewerAnnotationException("Only a line, a polygon or connected lines have points to move.");
        if (index < 0 || 2 * index + 1 >= a.Vertices.Count) throw new ViewerAnnotationException("That point is not one of the shape's points.");
        if (!Finite(to)) throw new ViewerAnnotationException("A point must be on the page.");
        var g = Geometry(a.Page);
        var on = OnPage(to, g);
        var (x, y) = g.ToUser(on.X, on.Y);
        if (a.Kind == ViewerAnnotationKind.Line)
        {
            int other = index == 0 ? 1 : 0;
            double dx = x - a.Vertices[2 * other], dy = y - a.Vertices[2 * other + 1];
            if (Math.Sqrt(dx * dx + dy * dy) < MinShapeSize) return false;
        }
        if (ReferenceEquals(Store.MoveVertex(id, index, x, y, DateTimeOffset.UtcNow), a)) return false;
        _edits.Edit();
        return true;
    }

    /// <summary>
    /// A text box's place for its text, on the shown page: wrapped at <see cref="FreeTextWidth"/>
    /// (less near the page's right edge) and exactly as tall as its lines, measured with the fonts,
    /// shaping and wrap of the appearance the engine draws (on a turned page the appearance is
    /// drawn upright as shown, so the shown width is the width the text wraps at). Refused when a
    /// character has no font on this device: the appearance would leave it out.
    /// </summary>
    private static ViewerBox FreeTextBox(ViewerPageGeometry g, ViewerPoint topLeft, string text, double size, double border = 0)
    {
        double x = Math.Min(topLeft.X, Math.Max(0, g.ShownWidth - 40));
        double width = Math.Min(FreeTextWidth, g.ShownWidth - x);
        double height = Math.Min(MeasureText(text, size, width, border).Height + 0.5, g.ShownHeight);
        double y = Math.Min(topLeft.Y, g.ShownHeight - height);
        return ClampBox(g.ToUser(new ViewerRect(x, Math.Max(0, y), width, height)), g);
    }

    /// <summary>The text laid out as the engine draws a text box (/DA /Helv, a border <paramref name="border"/> wide); refused when a font is missing.</summary>
    private static PdfFreeTextLayout MeasureText(string text, double size, double width, double border = 0)
    {
        var layout = PdfAnnotationAppearances.MeasureFreeText(text, "Helv", size, width, border)
            ?? throw new ViewerAnnotationException("This device has no font to draw a text box with.");
        if (layout.Missing > 0)
            throw new ViewerAnnotationException(layout.Missing == 1
                ? "One character of this text has no font on this device, so it would not show in the text box. Remove it and try again."
                : $"{layout.Missing} characters of this text have no font on this device, so they would not show in the text box. Remove them and try again.");
        return layout;
    }

    /// <summary>The longest name a dynamic stamp shows (its second line stays within <see cref="ViewerAnnotationStore.MaxStampSubtitleLength"/>).</summary>
    public const int MaxStampSignerLength = 48;

    /// <summary>
    /// The stamps a reader can place: the engine's standard stamps (<see cref="PdfStamps.Standard"/>),
    /// then its dynamic stamps (<see cref="PdfStamps.Dynamic"/>), which add who stamped and when.
    /// </summary>
    public static IReadOnlyList<PdfStandardStamp> Stamps { get; } = [.. PdfStamps.Standard, .. PdfStamps.Dynamic];

    /// <summary>
    /// A stamp centred on a point of the shown page, at the engine's usual size for its label
    /// (<see cref="PdfStamps.DefaultSize"/>), kept on the page and upright as the page is shown (on
    /// a page with /Rotate its appearance is turned by its form's /Matrix). A dynamic stamp needs
    /// <paramref name="signer"/>: its second line names them and <paramref name="when"/> (now when
    /// null), and they are its author. The name stays in the document; nothing is sent anywhere.
    /// </summary>
    public ViewerAnnotation AddStamp(int page, ViewerPoint at, PdfStandardStamp stamp, string? signer = null, DateTime? when = null)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        var g = Geometry(page);
        if (!Stamps.Contains(stamp)) throw new ViewerAnnotationException("That is not one of the viewer's stamps.");
        if (!Finite(at)) throw new ViewerAnnotationException("Tap on the page where the stamp goes.");
        string? subtitle = null;
        string author = Author;
        if (stamp.Dynamic)
        {
            string name = new string((signer ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (name.Length == 0) throw new ViewerAnnotationException("A stamp with a name and date needs your name.");
            if (name.Length > MaxStampSignerLength) name = name[..MaxStampSignerLength].TrimEnd();
            subtitle = PdfStamps.DynamicLine(name, when ?? DateTime.Now);
            author = name;
        }
        var (w, h) = PdfStamps.DefaultSize(stamp.Label, stamp.Dynamic);
        w = Math.Min(w, g.ShownWidth);
        h = Math.Min(h, g.ShownHeight);
        var p = OnPage(at, g);
        var rect = new ViewerRect(Math.Clamp(p.X - w / 2, 0, g.ShownWidth - w), Math.Clamp(p.Y - h / 2, 0, g.ShownHeight - h), w, h);
        var a = New(ViewerAnnotationKind.Stamp, page, ClampBox(g.ToUser(rect), g), null) with
        {
            StampName = stamp.Name,
            StampSubtitle = subtitle,
            StampTurn = g.Rotation is 90 or 180 or 270 ? g.Rotation : 0,
            Author = author,
        };
        return Add(a);
    }

    /// <summary>A drag smaller than this (points of the shown page, either way) places a custom stamp at its usual size, as a click does.</summary>
    public const double MinStampDrag = 8;

    /// <summary>The most bytes the custom stamps of one document may hold together (each picture or page counted once).</summary>
    public const long MaxCustomStampBytes = 48L * 1024 * 1024;

    /// <summary>
    /// A custom stamp (<see cref="ViewerCustomStamp"/>: a picture or a PDF page) as one undo step,
    /// kept to its shape: in <paramref name="box"/> (a rectangle of the shown page) as large as fits
    /// and centred there, or, for a box smaller than <see cref="MinStampDrag"/> either way (a click
    /// at its corner), at its usual size (<see cref="ViewerCustomStamp.DefaultSize"/>) centred on
    /// that point. It is kept on the page (made smaller when the page is smaller) and drawn upright
    /// as the page is shown. Refused when a number is not finite, or the document's custom stamps
    /// would hold more than <see cref="MaxCustomStampBytes"/>.
    /// </summary>
    public ViewerAnnotation AddCustomStamp(int page, ViewerRect box, ViewerCustomStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        var g = Geometry(page);
        if (!double.IsFinite(box.X) || !double.IsFinite(box.Y) || !double.IsFinite(box.Width) || !double.IsFinite(box.Height))
            throw new ViewerAnnotationException("Tap or drag on the page where the stamp goes.");
        var r = new ViewerRect(Math.Min(box.X, box.X + box.Width), Math.Min(box.Y, box.Y + box.Height), Math.Abs(box.Width), Math.Abs(box.Height));
        double w, h, cx, cy;
        if (r.Width >= MinStampDrag && r.Height >= MinStampDrag)
        {
            (w, h) = stamp.FitInside(r.Width, r.Height);
            (cx, cy) = (r.X + r.Width / 2, r.Y + r.Height / 2);
        }
        else
        {
            (w, h) = stamp.DefaultSize;
            (cx, cy) = (r.X, r.Y);
        }
        if (w > g.ShownWidth || h > g.ShownHeight)
            (w, h) = stamp.FitInside(Math.Min(w, g.ShownWidth), Math.Min(h, g.ShownHeight));
        var c = OnPage(new ViewerPoint(cx, cy), g);
        var rect = new ViewerRect(Math.Clamp(c.X - w / 2, 0, g.ShownWidth - w), Math.Clamp(c.Y - h / 2, 0, g.ShownHeight - h), w, h);
        CheckCanAnnotate();
        // The stamps undo and redo can bring back count too: they are held in memory, and written again when they come back.
        long held = ViewerAnnotationStore.CustomStampBytes(Store.HeldStamps.Append(stamp));
        if (held > MaxCustomStampBytes)
            throw new ViewerAnnotationException($"The custom stamps of one document can hold at most {MaxCustomStampBytes / (1024 * 1024)} MB of pictures and pages; this one would make it more.");
        var a = New(ViewerAnnotationKind.Stamp, page, ClampBox(g.ToUser(rect), g), null) with
        {
            StampName = ViewerCustomStamp.StampName,
            StampTurn = g.Rotation is 90 or 180 or 270 ? g.Rotation : 0,
            CustomStamp = stamp,
        };
        return Add(a);
    }

    /// <summary>
    /// A custom stamp's box made to its shape again: the largest box of the stamp's shape (upright as
    /// its turn shows it) inside <paramref name="box"/>, centred there.
    /// </summary>
    private static ViewerBox Shaped(ViewerBox box, ViewerCustomStamp stamp, int turn)
    {
        bool quarter = (turn % 360 + 360) % 360 is 90 or 270;
        double aspect = quarter ? 1 / stamp.Aspect : stamp.Aspect;
        double w = box.Width, h = box.Height;
        if (w <= 0 || h <= 0) return box;
        if (w / h > aspect) w = h * aspect; else h = w / aspect;
        double cx = (box.X1 + box.X2) / 2, cy = (box.Y1 + box.Y2) / 2;
        return new ViewerBox(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2);
    }

    /// <summary>A stamp's turn snaps to a multiple of this many degrees (as Shift does in the desktop app)…</summary>
    public const double StampTurnStep = 15;

    /// <summary>…when it comes within this many degrees of one.</summary>
    public const double StampTurnSnap = 4;

    /// <summary>
    /// <paramref name="degrees"/> brought into [0, 360) and snapped to the nearest multiple of
    /// <see cref="StampTurnStep"/> when within <see cref="StampTurnSnap"/> of it, so that a turn by
    /// finger finds upright, a quarter turn or 45 degrees easily. 0 for a number that is not finite.
    /// </summary>
    public static double SnapStampTurn(double degrees)
    {
        double d = PdfStamps.NormalizeDegrees(degrees);
        double near = Math.Round(d / StampTurnStep) * StampTurnStep;
        return Math.Abs(d - near) <= StampTurnSnap ? PdfStamps.NormalizeDegrees(near) : d;
    }

    /// <summary>
    /// A stamp's own size before its turn and its turn as drawn (degrees counter-clockwise in default
    /// user space): as turned or read from the file, else, for one made here, its box (sideways for a
    /// quarter turn) and <see cref="ViewerAnnotation.StampTurn"/>. Null for another kind, and for a
    /// file's stamp without an appearance (there is nothing to turn).
    /// </summary>
    public static (double Width, double Height, double Degrees)? StampFrame(ViewerAnnotation a)
    {
        if (a.Kind != ViewerAnnotationKind.Stamp) return null;
        if (a.StampRotation is double r && a.StampWidth > 0 && a.StampHeight > 0) return (a.StampWidth, a.StampHeight, r);
        if (a.FromFile) return null;
        var (degrees, w, h) = ViewerAnnotationPdf.StampLayout(a);
        return w > 0 && h > 0 ? (w, h, degrees) : null;
    }

    /// <summary>
    /// The four corners of a stamp's own rectangle as it is drawn (user space, turned about the box's
    /// centre): to outline it while it is turned. Empty when it cannot be turned.
    /// </summary>
    public static IReadOnlyList<ViewerPoint> StampCorners(ViewerAnnotation a, double? degrees = null)
    {
        if (StampFrame(a) is not var (w, h, d)) return [];
        double t = (degrees ?? d) * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t);
        double cx = (a.Box.X1 + a.Box.X2) / 2, cy = (a.Box.Y1 + a.Box.Y2) / 2;
        return new[] { (-w / 2, h / 2), (w / 2, h / 2), (w / 2, -h / 2), (-w / 2, -h / 2) }
            .Select(p => new ViewerPoint(cx + p.Item1 * c - p.Item2 * s, cy + p.Item1 * s + p.Item2 * c)).ToArray();
    }

    /// <summary>
    /// Turns a stamp about its centre to <paramref name="degrees"/> counter-clockwise as drawn in
    /// default user space (0 upright on an unturned page), as one undo step: its own size is kept,
    /// its box becomes the turned stamp's (moved back onto the page when it would reach past an
    /// edge) and its appearance is turned by its form's /Matrix when written, as the desktop app
    /// turns it. A file's stamp keeps its appearance. False when the turn is the same or not a
    /// finite number; refused for a stamp that cannot be turned (<see cref="StampFrame"/>) or that,
    /// turned, would not fit on its page.
    /// </summary>
    public bool TurnStamp(string id, double degrees)
    {
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (a.Kind != ViewerAnnotationKind.Stamp) throw new ViewerAnnotationException("Only a stamp can be turned.");
        if (!double.IsFinite(degrees)) return false;
        if (StampFrame(a) is not var (w, h, now)) throw new ViewerAnnotationException("This stamp has no appearance to turn.");
        double to = PdfStamps.NormalizeDegrees(Math.Round(degrees, 3));
        double change = Math.Abs(to - now);
        if (Math.Min(change, 360 - change) < 1e-3) return false;
        Store.Update(PlacedStamp(a, (a.Box.X1 + a.Box.X2) / 2, (a.Box.Y1 + a.Box.Y2) / 2, w, h, to, "Turned like that, the stamp would not fit on its page."));
        _edits.Edit();
        return true;
    }

    /// <summary>
    /// Resizes a stamp as a whole by <paramref name="factor"/>, as one undo step: its shape and turn
    /// stay, and so does the corner opposite <paramref name="corner"/> (an index into
    /// <see cref="StampCorners"/>), unless the stamp must move back onto its page. Its shorter side
    /// stays at least <see cref="MinStampDrag"/>. False when the size does not change; refused for
    /// a stamp without an appearance, or one that would not fit on its page.
    /// </summary>
    public bool ResizeStamp(string id, int corner, double factor)
    {
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (a.Kind != ViewerAnnotationKind.Stamp) throw new ViewerAnnotationException("Only a stamp is resized like this.");
        if (!double.IsFinite(factor) || corner is < 0 or > 3) return false;
        if (StampFrame(a) is not var (w, h, turn)) throw new ViewerAnnotationException("This stamp has no appearance to resize.");
        // One that is smaller already may stay so, but gets no smaller.
        factor = Math.Clamp(factor, Math.Min(1, MinStampDrag / Math.Min(w, h)), ViewerAnnotationStore.MaxStampSide / Math.Max(w, h));
        if (Math.Abs(factor - 1) * Math.Max(w, h) < 0.01) return false;
        var fixedCorner = StampCorners(a)[(corner + 2) % 4];
        double cx = fixedCorner.X + ((a.Box.X1 + a.Box.X2) / 2 - fixedCorner.X) * factor, cy = fixedCorner.Y + ((a.Box.Y1 + a.Box.Y2) / 2 - fixedCorner.Y) * factor;
        Store.Update(PlacedStamp(a, cx, cy, w * factor, h * factor, turn, "At that size, the stamp would not fit on its page."));
        _edits.Edit();
        return true;
    }

    /// <summary>The stamp at its own size and turn around a centre, moved back onto the page when it would reach past an edge.</summary>
    private ViewerAnnotation PlacedStamp(ViewerAnnotation a, double cx, double cy, double w, double h, double degrees, string tooLarge)
    {
        var m = Geometry(a.Page).MediaBox;
        var r = PdfStamps.RotatedBounds(new PdfEngine.Geometry.PdfPoint(cx, cy), w, h, degrees);
        if (r.Width > m.Width + 0.01 || r.Height > m.Height + 0.01) throw new ViewerAnnotationException(tooLarge);
        double dx = Math.Max(0, m.Left - r.Left) - Math.Max(0, r.Right - m.Right), dy = Math.Max(0, m.Top - r.Top) - Math.Max(0, r.Bottom - m.Bottom);
        var box = new ViewerBox(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy);
        return a with { StampRotation = PdfStamps.NormalizeDegrees(degrees), StampWidth = w, StampHeight = h, Box = ClampBox(box, Geometry(a.Page)), Modified = DateTimeOffset.UtcNow };
    }

    /// <summary>
    /// A turned stamp given a new box (resized): its own size follows, scaled as a whole (by the
    /// width; side by side for a quarter turn), and the box is made the turned stamp's again around
    /// the new box's centre, so it keeps its shape.
    /// </summary>
    private static ViewerAnnotation Resized(ViewerAnnotation old, ViewerAnnotation a)
    {
        if (old.Box.Width <= 0 || old.Box.Height <= 0) return a;
        double sx = a.Box.Width / old.Box.Width, sy = a.Box.Height / old.Box.Height;
        double turn = PdfStamps.NormalizeDegrees(a.StampRotation ?? 0);
        bool quarter = Math.Abs(turn % 90) < 1e-3 || Math.Abs(turn % 90 - 90) < 1e-3;
        bool sideways = quarter && Math.Abs(turn - 90) < 1e-3 || Math.Abs(turn - 270) < 1e-3;
        double w, h;
        if (!quarter) (w, h) = (a.StampWidth * sx, a.StampHeight * sx);
        else if (sideways) (w, h) = (a.StampWidth * sy, a.StampHeight * sx);
        else (w, h) = (a.StampWidth * sx, a.StampHeight * sy);
        if (!(w > 0 && h > 0)) return a;
        w = Math.Min(w, ViewerAnnotationStore.MaxStampSide);
        h = Math.Min(h, ViewerAnnotationStore.MaxStampSide);
        if (quarter) return a with { StampWidth = w, StampHeight = h };
        var r = PdfStamps.RotatedBounds(new PdfEngine.Geometry.PdfPoint((a.Box.X1 + a.Box.X2) / 2, (a.Box.Y1 + a.Box.Y2) / 2), w, h, turn);
        return a with { StampWidth = w, StampHeight = h, Box = new ViewerBox(r.Left, r.Top, r.Right, r.Bottom) };
    }

    /// <summary>The text a stamp shows ("APPROVED"), from its /Name; "STAMP" for a name the viewer does not offer.</summary>
    public static string StampLabel(string name) => Stamps.FirstOrDefault(s => s.Name == name)?.Label ?? "STAMP";

    private static bool Finite(ViewerPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    private static ViewerPoint OnPage(ViewerPoint p, ViewerPageGeometry g) => new(Math.Clamp(p.X, 0, g.ShownWidth), Math.Clamp(p.Y, 0, g.ShownHeight));

    /// <summary>Highlights, underlines or strikes out the selected text. Null when nothing is selected.</summary>
    public ViewerAnnotation? MarkText(ViewerAnnotationKind kind, ViewerTextSelection selection, string? color = null)
    {
        if (kind is not (ViewerAnnotationKind.Highlight or ViewerAnnotationKind.Underline or ViewerAnnotationKind.StrikeOut))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (selection.IsEmpty) return null;
        var g = Geometry(selection.Page);
        var quads = selection.Bands.SelectMany(g.ToQuad).ToArray();
        if (quads.Length == 0) return null;
        return Add(New(kind, selection.Page, ClampBox(ViewerBox.Around(quads), g), color) with { QuadPoints = quads });
    }

    /// <summary>
    /// Highlights, underlines or strikes out a selection that runs across pages (each page's part,
    /// <see cref="ViewerTextSpan.Parts"/>): one annotation per page, added together as one undo step.
    /// Empty when nothing is selected.
    /// </summary>
    public IReadOnlyList<ViewerAnnotation> MarkText(ViewerAnnotationKind kind, IReadOnlyList<ViewerTextSelection> selections, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(selections);
        if (kind is not (ViewerAnnotationKind.Highlight or ViewerAnnotationKind.Underline or ViewerAnnotationKind.StrikeOut))
            throw new ArgumentOutOfRangeException(nameof(kind));
        var marks = new List<ViewerAnnotation>();
        foreach (var selection in selections)
        {
            if (selection.IsEmpty) continue;
            var g = Geometry(selection.Page);
            var quads = selection.Bands.SelectMany(g.ToQuad).ToArray();
            if (quads.Length == 0) continue;
            marks.Add(New(kind, selection.Page, ClampBox(ViewerBox.Around(quads), g), color) with { QuadPoints = quads });
        }
        if (marks.Count == 0) return [];
        CheckCanAnnotate();
        var added = Store.Add(marks);
        foreach (var a in added) MadeHere.Add(a.Id);
        _edits.Edit();
        return added;
    }

    /// <summary>Changes an annotation's text (a note's comment); false when it is the same.</summary>
    public bool SetContents(string id, string text)
    {
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        text = Clip(text);
        if (text == a.Contents) return false;
        if (a.Kind == ViewerAnnotationKind.FreeText && string.IsNullOrWhiteSpace(text)) throw new ViewerAnnotationException("A text box needs text; delete it instead.");
        var changed = a with { Contents = text, Modified = DateTimeOffset.UtcNow };
        // A text box made here fits its new text; one from the file, or one the reader sized, keeps its size.
        if (a.Kind == ViewerAnnotationKind.FreeText)
        {
            var g = Geometry(a.Page);
            var shown = g.ToShown(a.Box);
            // A callout's text box has a border: it is measured with it.
            double border = a.IsCallout ? a.StrokeWidth : 0;
            if (_sizedByReader.Contains(a.Id)) MeasureText(text, a.FontSize, Math.Max(shown.Width, 1), border); // only the fonts are checked
            else if (!a.FromFile) changed = changed with { Box = FreeTextBox(g, new ViewerPoint(shown.X, shown.Y), text, a.FontSize, border) };
            else MeasureText(text, a.FontSize, FreeTextWidth, border); // its size is kept: only the fonts are checked
            // A callout's box that changed size keeps its anchor: the line meets the box again.
            if (a.IsCallout && changed.Box != a.Box) changed = ViewerCallout.Relaid(changed, g);
        }
        Store.Update(changed);
        _edits.Edit();
        return true;
    }

    /// <summary>Changes an annotation's colour; false when it is the same, or it is a stamp (drawn in the colour of its kind).</summary>
    public bool SetColor(string id, string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (a.Kind == ViewerAnnotationKind.Stamp || string.Equals(a.Color, color, StringComparison.OrdinalIgnoreCase)) return false;
        Store.Update(a with { Color = color, Modified = DateTimeOffset.UtcNow });
        _edits.Edit();
        return true;
    }

    /// <summary>
    /// Changes a shape's fill, dash and (for a line or connected lines) line endings as one undo
    /// step; its box grows to hold new endings. False when nothing changed, or it is not a shape
    /// whose style may change (a measurement keeps its own).
    /// </summary>
    public bool SetShapeStyle(string id, ViewerShapeStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (!a.HasShapeStyle) return false;
        var was = ViewerShapeStyle.Of(a);
        var s = a.HasEndings ? style : style with { Start = was.Start, End = was.End };
        if (s.SameAs(was)) return false;
        var changed = a with { FillColor = s.Fill, Dash = s.Dash, StartEnding = s.Start, EndEnding = s.End, Modified = DateTimeOffset.UtcNow };
        // New endings may reach past the box: it grows to hold them.
        if (s.Start != was.Start || s.End != was.End) changed = changed with { Box = ViewerAnnotationStore.GrownForEndings(changed) };
        Store.Update(changed);
        _edits.Edit();
        return true;
    }

    /// <summary>
    /// Moves an annotation by (<paramref name="dx"/>, <paramref name="dy"/>) points of the shown
    /// page, kept on its page. False when it did not move (stopped by the page edge, a reply, or a
    /// move that is not a finite number).
    /// </summary>
    public bool Move(string id, double dx, double dy)
    {
        CheckCanAnnotate();
        var a = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || a.Kind == ViewerAnnotationKind.Reply) return false;
        var g = Geometry(a.Page);
        var (ux, uy) = g.ToUserDelta(Math.Clamp(dx, -g.ShownWidth, g.ShownWidth), Math.Clamp(dy, -g.ShownHeight, g.ShownHeight));
        // The store keeps the box on the page (as here): a move that the page edge stops is no step.
        var m = g.MediaBox;
        static double Clamp(double v, double lo, double hi) => lo > hi ? 0 : Math.Clamp(v, lo, hi);
        if (Clamp(ux, m.Left - a.Box.X1, m.Right - a.Box.X2) == 0 && Clamp(uy, m.Top - a.Box.Y1, m.Bottom - a.Box.Y2) == 0) return false;
        Store.Move(id, ux, uy, DateTimeOffset.UtcNow);
        _edits.Edit();
        return true;
    }

    /// <summary>Deletes an annotation with its replies; false when it is not there.</summary>
    public bool Delete(string id)
    {
        CheckCanAnnotate();
        if (Store.Delete(new ViewerAnnotationFilter(new HashSet<string>(StringComparer.Ordinal) { id })).Count == 0) return false;
        _edits.Edit();
        return true;
    }

    // ------------------------------------------------------------------ a host page's annotations (the embed SDK)

    /// <summary>
    /// Adds annotations a host page gives (all or none), as the store checks them: a missing
    /// author is the reader's name, missing dates are now. They are not the reader's own
    /// (<see cref="MadeHere"/>): the page made them.
    /// </summary>
    public IReadOnlyList<ViewerAnnotation> AddAnnotations(IReadOnlyList<ViewerAnnotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        CheckCanAnnotate();
        var now = DateTimeOffset.UtcNow;
        var added = Store.Add(annotations.Select(a => a with
        {
            Author = a.Author.Length > 0 ? a.Author : Author,
            Created = a.Created != default ? a.Created : now,
            Modified = a.Modified != default ? a.Modified : now,
        }).ToList());
        if (added.Count > 0) _edits.Edit();
        return added;
    }

    /// <summary>
    /// Replaces the annotation with the same id by one a host page gives: a missing author or
    /// creation date stays the annotation's, the modification date is now. With
    /// <paramref name="keepDash"/> (the page gave no dash) the dash stays.
    /// </summary>
    public ViewerAnnotation UpdateAnnotation(ViewerAnnotation annotation, bool keepDash = false)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        CheckCanAnnotate();
        var old = Store.Find(annotation.Id) ?? throw new ViewerAnnotationException($"No annotation has the id \"{annotation.Id}\".");
        // A stamp keeps the turn given with its handle (a host page does not give it), and its own size follows a new box.
        if (old.Kind == ViewerAnnotationKind.Stamp && annotation.Kind == ViewerAnnotationKind.Stamp && old.StampRotation != null)
        {
            if (annotation.StampRotation == null) annotation = annotation with { StampRotation = old.StampRotation, StampWidth = old.StampWidth, StampHeight = old.StampHeight };
            if (annotation.Page == old.Page && annotation.StampRotation == old.StampRotation && annotation.StampWidth == old.StampWidth
                && annotation.StampHeight == old.StampHeight && (annotation.Box.Width != old.Box.Width || annotation.Box.Height != old.Box.Height))
                annotation = Resized(old, annotation);
        }
        // A custom stamp keeps what it draws and its turn (the host page has neither), and its shape: a new box is fitted to it.
        if (old.CustomStamp is { } turnedCustom && annotation.Kind == ViewerAnnotationKind.Stamp && annotation.StampRotation != null)
        {
            // Turned with its handle: its box was made the turned stamp's above.
            annotation = annotation with { CustomStamp = turnedCustom, StampName = old.StampName, StampSubtitle = null };
        }
        else if (old.CustomStamp is { } custom && annotation.Kind == ViewerAnnotationKind.Stamp)
        {
            // On another page it reads upright as that page is shown.
            int rotation = Geometry(annotation.Page).Rotation;
            int turn = annotation.Page == old.Page ? old.StampTurn : rotation is 90 or 180 or 270 ? rotation : 0;
            annotation = annotation with { CustomStamp = custom, StampName = old.StampName, StampTurn = turn, StampSubtitle = null };
            if (annotation.Box != old.Box || turn != old.StampTurn) annotation = annotation with { Box = Shaped(annotation.Box, custom, turn) };
        }
        // A callout whose box moved but whose line was given back as it was keeps its anchor: the line meets the box again.
        if (annotation.IsCallout && old.IsCallout && annotation.Page == old.Page && annotation.Box != old.Box && annotation.Callout.SequenceEqual(old.Callout))
            annotation = ViewerCallout.Relaid(annotation, Geometry(old.Page));
        var updated = Store.Update(annotation with
        {
            // Authorship is not rewritten: without an author given, the annotation keeps its own (empty stays empty).
            Author = annotation.Author.Length > 0 ? annotation.Author : old.Author,
            Created = annotation.Created != default ? annotation.Created : old.Created,
            Modified = DateTimeOffset.UtcNow,
            Dash = keepDash ? old.Dash : annotation.Dash,
        });
        _edits.Edit();
        return updated;
    }

    /// <summary>Deletes the annotations the filter matches, with their replies and statuses; returns them.</summary>
    public IReadOnlyList<ViewerAnnotation> DeleteAnnotations(ViewerAnnotationFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        CheckCanAnnotate();
        var removed = Store.Delete(filter);
        if (removed.Count > 0) _edits.Edit();
        return removed;
    }

    public bool Undo()
    {
        CheckCanAnnotate();
        if (!Store.Undo()) return false;
        _edits.Edit();
        return true;
    }

    public bool Redo()
    {
        CheckCanAnnotate();
        if (!Store.Redo()) return false;
        _edits.Edit();
        return true;
    }

    /// <summary>An annotation the reader makes here: added, and remembered as made on this device.</summary>
    private ViewerAnnotation Add(ViewerAnnotation a)
    {
        CheckCanAnnotate();
        var added = Store.Add([a])[0];
        MadeHere.Add(added.Id);
        _edits.Edit();
        return added;
    }

    private void CheckCanAnnotate()
    {
        if (!CanAnnotate) throw new ViewerAnnotationException(Restriction("This document does not allow annotations."));
    }

    private static string Clip(string text) => text.Length > ViewerAnnotationStore.MaxContentsLength ? text[..ViewerAnnotationStore.MaxContentsLength] : text;

    private static ViewerBox ClampBox(ViewerBox b, ViewerPageGeometry g)
    {
        var m = g.MediaBox;
        return new ViewerBox(Math.Clamp(b.X1, m.Left, m.Right), Math.Clamp(b.Y1, m.Top, m.Bottom), Math.Clamp(b.X2, m.Left, m.Right), Math.Clamp(b.Y2, m.Top, m.Bottom));
    }

    private static bool Contains(ViewerRect r, ViewerPoint p, double slack) =>
        p.X >= r.X - slack && p.X <= r.X + r.Width + slack && p.Y >= r.Y - slack && p.Y <= r.Y + r.Height + slack;

    /// <summary>What an annotation is, for a list or a message.</summary>
    public static string Label(ViewerAnnotationKind kind) => kind switch
    {
        ViewerAnnotationKind.Highlight => "Highlight",
        ViewerAnnotationKind.Underline => "Underline",
        ViewerAnnotationKind.StrikeOut => "Strike-through",
        ViewerAnnotationKind.Note => "Note",
        ViewerAnnotationKind.FreeText => "Text box",
        ViewerAnnotationKind.Ink => "Drawing",
        ViewerAnnotationKind.Square => "Rectangle",
        ViewerAnnotationKind.Circle => "Ellipse",
        ViewerAnnotationKind.Line => "Line",
        ViewerAnnotationKind.Polygon => "Polygon",
        ViewerAnnotationKind.PolyLine => "Connected lines",
        ViewerAnnotationKind.Stamp => "Stamp",
        _ => "Reply",
    };

    /// <summary>What an annotation is, for a list or a message: a text box with a line is a callout.</summary>
    public static string Label(ViewerAnnotation a) => a.IsCallout ? "Callout" : Label(a.Kind);

    /// <summary>
    /// The annotations as a list: each one that starts a thread, then its replies with their
    /// level. Statuses are not lines of their own: each line carries its annotation's review status.
    /// </summary>
    public IReadOnlyList<ViewerAnnotationListItem> List()
    {
        var list = Store.Current;
        var replies = list.Where(a => a.Kind == ViewerAnnotationKind.Reply).ToLookup(a => a.InReplyTo);
        var result = new List<ViewerAnnotationListItem>();
        foreach (var a in list.Where(a => a.Kind != ViewerAnnotationKind.Reply)) AddThread(result, a, 0, replies);
        return result;
    }

    /// <summary>
    /// One thread: the annotation <paramref name="id"/> answers none of, or the one given, then
    /// its replies (not its statuses) with their level. Empty when it is not there or is a status.
    /// </summary>
    public IReadOnlyList<ViewerAnnotationListItem> Thread(string id)
    {
        if (Store.Find(id) is not { IsStatus: false } a) return [];
        var replies = Store.Current.Where(r => r.Kind == ViewerAnnotationKind.Reply).ToLookup(r => r.InReplyTo);
        var result = new List<ViewerAnnotationListItem>();
        AddThread(result, a, 0, replies);
        return result;
    }

    private void AddThread(List<ViewerAnnotationListItem> result, ViewerAnnotation a, int level, ILookup<string, ViewerAnnotation> replies)
    {
        // A stamp without a comment is listed by what it shows.
        string summary = a.Kind == ViewerAnnotationKind.Stamp && string.IsNullOrWhiteSpace(a.Contents)
            ? a.IsCustomStamp ? "Custom stamp" : StampLabel(a.StampName)
            : Summary(a.Contents);
        result.Add(new ViewerAnnotationListItem(a, level, Label(a), summary, ReviewState(replies[a.Id])));
        // The store keeps threads within the depth limit; the level check is a second guard.
        if (level < ViewerAnnotationStore.MaxReplyDepth)
            foreach (var r in replies[a.Id].Where(r => !r.IsStatus)) AddThread(result, r, level + 1, replies);
    }

    // ------------------------------------------------------------------ replies and review status

    /// <summary>The review statuses of Acrobat's Review model, as the desktop viewer offers them; "None" clears the status.</summary>
    public static IReadOnlyList<string> ReviewStates { get; } = ["Accepted", "Rejected", "Cancelled", "Completed", "None"];

    /// <summary>The state model of review statuses (/StateModel /Review).</summary>
    public const string ReviewStateModel = "Review";

    /// <summary>
    /// The ids of the annotations made on this device: those this session makes are added, and a
    /// viewer adds the ones it kept from earlier sessions. An annotation imported from XFDF or read
    /// from a file is not among them, even when it carries the reader's name.
    /// </summary>
    public ISet<string> MadeHere { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// An annotation the reader may change and delete as their own: made on this device
    /// (<see cref="MadeHere"/>) under the name they have now (set, and its author). A name alone
    /// is not enough: anyone can write any name into a file.
    /// </summary>
    public bool IsOwn(ViewerAnnotation a) =>
        Author.Length > 0 && string.Equals(a.Author, Author, StringComparison.Ordinal) && MadeHere.Contains(a.Id);

    /// <summary>
    /// What deleting annotation <paramref name="id"/> also deletes: the number of replies under it
    /// (statuses not counted) and how many of them other people wrote (not the reader's own).
    /// </summary>
    public (int Replies, int ByOthers) DeletedWith(string id)
    {
        var replies = Store.DeletedWith(id).Where(a => !a.IsStatus).ToList();
        return (replies.Count, replies.Count(a => !IsOwn(a)));
    }

    /// <summary>
    /// A reply to annotation <paramref name="parentId"/> (a comment or a reply) with the reader's
    /// text, under their name; null when the text is empty. Written as Acrobat and the desktop
    /// viewer write one: a note with /IRT, /RT /R, the Comment icon and /F 28.
    /// </summary>
    public ViewerAnnotation? AddReply(string parentId, string text)
    {
        CheckCanAnnotate();
        var parent = Store.Find(parentId) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (parent.IsStatus) throw new ViewerAnnotationException("A status cannot be answered.");
        text = Clip(text.Trim());
        if (text.Length == 0) return null;
        return Add(NewReply(parent, text));
    }

    private ViewerAnnotation NewReply(ViewerAnnotation parent, string text)
    {
        var now = DateTimeOffset.UtcNow;
        return new ViewerAnnotation
        {
            Id = ViewerAnnotationStore.NewId(),
            Page = parent.Page,
            Kind = ViewerAnnotationKind.Reply,
            Box = parent.Box,
            InReplyTo = parent.Id,
            Color = ViewerAnnotationPdf.DefaultColor(ViewerAnnotationKind.Reply),
            Contents = text,
            Author = Author,
            Created = now,
            Modified = now,
        };
    }

    /// <summary>
    /// The review status of annotation <paramref name="id"/>: the latest Review status set on it
    /// (by date, then as listed), or null when there is none or it was cleared ("None").
    /// </summary>
    public string? ReviewStateOf(string id) =>
        ReviewState(Store.Current.Where(a => a.Kind == ViewerAnnotationKind.Reply && a.InReplyTo == id));

    private static string? ReviewState(IEnumerable<ViewerAnnotation> replies)
    {
        var latest = replies.Where(r => r.IsStatus && string.Equals(r.StateModel, ReviewStateModel, StringComparison.OrdinalIgnoreCase))
            .Select((r, i) => (r, i)).OrderBy(x => x.r.Created).ThenBy(x => x.i).Select(x => x.r).LastOrDefault();
        return latest == null || string.Equals(latest.State, "None", StringComparison.OrdinalIgnoreCase) ? null : latest.State;
    }

    /// <summary>
    /// Sets the review status of annotation <paramref name="id"/> as Acrobat and the desktop viewer
    /// do: a hidden reply (/F 30) with /State and /StateModel /Review, under the reader's name,
    /// saying who set it. "None" clears it. One step in the undo history. Null when the status is
    /// the annotation's already; refused when it is not one of <see cref="ReviewStates"/>.
    /// </summary>
    public ViewerAnnotation? SetReviewState(string id, string state)
    {
        CheckCanAnnotate();
        var parent = Store.Find(id) ?? throw new ViewerAnnotationException("That annotation is no longer there.");
        if (parent.Kind == ViewerAnnotationKind.Reply) throw new ViewerAnnotationException("A status is set on a comment, not on a reply.");
        string known = ReviewStates.FirstOrDefault(s => string.Equals(s, state, StringComparison.OrdinalIgnoreCase))
            ?? throw new ViewerAnnotationException($"A review status is one of {string.Join(", ", ReviewStates)}.");
        if (string.Equals(ReviewStateOf(id) ?? "None", known, StringComparison.Ordinal)) return null;
        string by = Author.Length > 0 ? Author : "the reader";
        return Add(NewReply(parent, $"{known} set by {by}") with { State = known, StateModel = ReviewStateModel });
    }

    // ------------------------------------------------------------------ XFDF

    /// <summary>
    /// The annotations as an XFDF document (the engine's <see cref="PdfAnnotationXfdf"/>): replies
    /// with name, inreplyto and replyType "reply", statuses with state and statemodel.
    /// <paramref name="href"/> names the PDF.
    /// </summary>
    public string ExportXfdf(string? href = null) =>
        PdfAnnotationXfdf.Export(Store.Current.Select(a => ViewerAnnotationPdf.ToPdf(a, null)), href);

    /// <summary>
    /// Adds the annotations of an XFDF document as one change (one undo step), as the web viewer's
    /// importXfdf does: names in use get new ids, replies are linked to their parents (in the
    /// import or the document) or added on their own. Annotations off the document's pages or
    /// outside the store's limits are left out and counted. Refused when the text is not XFDF.
    /// </summary>
    public ViewerXfdfImport ImportXfdf(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        CheckCanAnnotate();
        PdfXfdfImport import;
        try
        {
            import = PdfAnnotationXfdf.ImportWithReport(xml);
        }
        catch (FormatException ex)
        {
            throw new ViewerAnnotationException("This is not an XFDF file that can be read: " + ex.Message);
        }
        int pages = Document.Geometry.Count;
        var onPages = import.Annotations.Where(p => p.PageNumber >= 1 && p.PageNumber <= pages).ToList();
        int skipped = import.Skipped + import.Annotations.Count - onPages.Count;
        var ids = Store.Current.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var taken = new List<ViewerAnnotation>();
        // The document's annotations and the ones taken so far, by id: a reply's thread depth is counted through them.
        var known = Store.Current.ToDictionary(a => a.Id, StringComparer.Ordinal);
        // Parents come before their replies: a reply whose parent was left out is left out too.
        foreach (var read in ViewerAnnotationPdf.FromXfdf(onPages, ids))
        {
            var a = read with
            {
                Author = read.Author.Length > 0 ? read.Author : Author,
                Created = read.Created != default ? read.Created : now,
                Modified = read.Modified != default ? read.Modified : now,
            };
            bool reply = a.Kind == ViewerAnnotationKind.Reply;
            if (!Store.Accepts(a)
                || reply && !known.ContainsKey(a.InReplyTo)
                // A reply deeper than the thread limit is left out (with its own replies).
                || reply && ViewerAnnotationPdf.Depth(known[a.InReplyTo], known) + 1 > ViewerAnnotationStore.MaxReplyDepth)
            {
                skipped++;
                continue;
            }
            known[a.Id] = a;
            taken.Add(a);
        }
        // The limits of the whole document refuse the whole import: leaving out an arbitrary part would mislead.
        if (taken.Count > ViewerAnnotationStore.MaxPerCall)
            throw new ViewerAnnotationException($"An XFDF file can add at most {ViewerAnnotationStore.MaxPerCall} annotations at once; this one has {taken.Count}.");
        if (Store.Current.Count + taken.Count > ViewerAnnotationStore.MaxAnnotations)
            throw new ViewerAnnotationException($"This XFDF file would give the document more than {ViewerAnnotationStore.MaxAnnotations} annotations ({Store.Current.Count} now, {taken.Count} to add); nothing was added.");
        if (ViewerAnnotationStore.Points(Store.Current) + ViewerAnnotationStore.Points(taken) > ViewerAnnotationStore.MaxPoints)
            throw new ViewerAnnotationException($"This XFDF file would give the document's annotations more than {ViewerAnnotationStore.MaxPoints} ink, quadPoints and vertices points together; nothing was added.");
        IReadOnlyList<ViewerAnnotation> added = [];
        if (taken.Count > 0)
        {
            added = Store.Add(taken);
            _edits.Edit();
        }
        return new ViewerXfdfImport(added.Count, skipped) { Annotations = added };
    }

    // ------------------------------------------------------------------ keeping the edits while the app is ended

    /// <summary>
    /// The reader's edits as a <see cref="ViewerEditSnapshot"/> for the document at
    /// <paramref name="location"/> whose bytes as opened have <paramref name="originalHash"/>
    /// (<see cref="ViewerEditSnapshot.Hash"/>): the annotations (a file's annotation that did not
    /// change is kept by its id only) and the form values the reader set.
    /// </summary>
    public ViewerEditSnapshot Snapshot(string location, string originalHash)
    {
        var file = new HashSet<ViewerAnnotation>(Store.FromFile, ReferenceEqualityComparer.Instance);
        return new ViewerEditSnapshot
        {
            Location = location,
            OriginalLength = Document.OriginalBytes.LongLength,
            OriginalHash = originalHash,
            Annotations = Store.Current.Select(a => file.Contains(a) ? new ViewerSnapshotItem(a.Id, null) : new ViewerSnapshotItem(null, a)).ToList(),
            Values = _values.Select(p => new KeyValuePair<string, IReadOnlyList<string>>(p.Key, p.Value)).ToList(),
        };
    }

    /// <summary>
    /// Gives the edits of <paramref name="snapshot"/> back to this session, opened on the same
    /// bytes, as one change (undo goes back to the file as opened): its annotations, when the
    /// document allows annotations, and the values of fields it still has, when it allows form
    /// filling, each checked as when the reader set it. Then <see cref="ApplyAsync"/> writes them.
    /// False when there was nothing to give back. Refused (nothing changed) when an annotation
    /// fails the store's checks.
    /// </summary>
    public bool Restore(ViewerEditSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var fileById = new Dictionary<string, ViewerAnnotation>(StringComparer.Ordinal);
        foreach (var f in Store.FromFile) fileById.TryAdd(f.Id, f);
        var list = new List<ViewerAnnotation>();
        foreach (var item in snapshot.Annotations)
        {
            if (item.KeptId is { } kept)
            {
                if (fileById.TryGetValue(kept, out var f)) list.Add(f);
                continue;
            }
            if (item.Annotation is not { } a) continue;
            // A file's annotation keeps its place in the file only where the file has it there.
            bool inFile = a.FromFile && fileById.TryGetValue(a.Id, out var at) && at.SourceIndex == a.SourceIndex && at.Page == a.Page;
            list.Add(inFile ? a : a with { SourceIndex = -1 });
        }
        bool changed = false;
        bool annotations = list.Count != Store.Current.Count || list.Where((a, i) => !ReferenceEquals(a, Store.Current[i])).Any();
        if (annotations && CanAnnotate)
        {
            Store.Restore(list);
            changed = true;
        }
        if (CanFillForms)
        {
            foreach (var (field, values) in snapshot.Values)
            {
                if (Widgets.FirstOrDefault(w => w.Name == field) is not { } widget || Normalize(widget, values, out _) is not { } taken) continue;
                if ((ValueOf(field) ?? widget.Values).SequenceEqual(taken, StringComparer.Ordinal)) continue;
                _values[field] = taken;
                changed = true;
            }
        }
        if (changed) _edits.Edit();
        return changed;
    }

    /// <summary>The first line of a text, at most 80 characters.</summary>
    private static string Summary(string text)
    {
        string line = text.Trim().Split('\n', 2)[0].Trim();
        return line.Length > 80 ? line[..79] + "…" : line;
    }

    // ------------------------------------------------------------------ writing and saving

    /// <summary>
    /// Writes the edits into the document until it has the latest or writing fails, one write at
    /// a time (a call while one runs returns at once: the running one takes the new edits too).
    /// A value the engine refuses goes back to what it was and is named in the result.
    /// </summary>
    public async Task<ViewerApplyResult> ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (_applying) return default;
        _applying = true;
        bool written = false;
        string? refused = null, failed = null;
        try
        {
            int attempts = 0;
            while (_edits.NeedsApply && attempts++ < 50)
            {
                int version = _edits.EditVersion;
                var fromFile = Store.FromFile;
                var current = Store.Current;
                var values = _values.Select(p => (p.Key, p.Value)).ToList();
                try
                {
                    if (BeforeWrite is { } before) await before(cancellationToken);
                    // The engine writes on a worker thread where there are threads (not in a browser).
                    if (OperatingSystem.IsBrowser())
                        await Document.ApplyEditsAsync(fromFile, current, values, cancellationToken);
                    else
                        await Task.Run(() => Document.ApplyEditsAsync(fromFile, current, values, cancellationToken), cancellationToken);
                }
                catch (PdfFieldValidationException ex)
                {
                    // The field's own rule refused the value: it goes back to what it was. The
                    // engine's validation message says what the rule wants; the field is named.
                    _values.Remove(ex.FieldName);
                    if (_lastField != null) _values.Remove(_lastField);
                    refused = $"{ex.FieldName}: {ex.Message}";
                    continue;
                }
                catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or InvalidOperationException && _lastField != null && _values.ContainsKey(_lastField))
                {
                    // Not the exception's own text: the field is named, with what went wrong.
                    string field = _lastField!;
                    _values.Remove(field);
                    refused = $"{field}: that value is not accepted ({ex.GetType().Name}).";
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    // Type names only, never document content. The version is not applied: the
                    // document stays dirty, and a save refuses bytes that lack these edits.
                    _edits.Failed(version);
                    failed = $"The changes could not be written into the document ({ex.GetType().Name}). They are not saved.";
                    break;
                }
                _edits.Applied(version);
                written = true;
                if (CanFillForms)
                {
                    // The bytes have the edit already: a failure to list the fields again keeps the
                    // last list, and the viewer still draws the pages again.
                    try
                    {
                        Widgets = await Document.GetFormWidgetsAsync(cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException and not OutOfMemoryException)
                    {
                    }
                }
                Written?.Invoke();
            }
        }
        catch (ObjectDisposedException)
        {
            // The document was closed.
        }
        finally
        {
            _applying = false;
        }
        var result = new ViewerApplyResult(written, refused, failed);
        // Whoever started the write (the viewer after a change, or a save), the viewer hears of a refusal or failure.
        if (refused != null || failed != null) Reported?.Invoke(result);
        return result;
    }

    /// <summary>
    /// A write refused a value or failed (<see cref="ViewerApplyResult.Refused"/>,
    /// <see cref="ViewerApplyResult.Failed"/>), whoever started it: the viewer tells the reader.
    /// Raised on the thread that called <see cref="ApplyAsync"/>.
    /// </summary>
    public event Action<ViewerApplyResult>? Reported;

    /// <summary>For tests: runs before each write of the edits (a slow or failing write).</summary>
    internal Func<CancellationToken, Task>? BeforeWrite { get; set; }

    /// <summary>
    /// Starts a save: the document's bytes with every edit (written first when needed), or null
    /// when they cannot have the latest edit or a save runs already. End it with <see cref="EndSave"/>.
    /// </summary>
    public async Task<ViewerSave?> BeginSaveAsync(CancellationToken cancellationToken = default)
    {
        if (!_edits.TryBeginSave()) return null;
        try
        {
            await WriteOutAsync(cancellationToken);
        }
        catch
        {
            _edits.EndSave();
            throw;
        }
        if (_applying || !_edits.Saving)
        {
            _edits.EndSave();
            return null;
        }
        int id = _edits.Post();
        if (id == 0) return null;
        try
        {
            return new ViewerSave(id, Document.Bytes);
        }
        catch
        {
            // No bytes to hand out (the document was closed): the save ends here.
            _edits.EndSave();
            throw;
        }
    }

    /// <summary>
    /// Waits until the document's bytes have every edit made so far, writing them when needed (a
    /// download or a print takes the bytes then). False when the latest edit could not be written.
    /// </summary>
    public async Task<bool> WriteAllAsync(CancellationToken cancellationToken = default)
    {
        await WriteOutAsync(cancellationToken);
        return !_applying && _edits.IsCurrent;
    }

    private async Task WriteOutAsync(CancellationToken cancellationToken)
    {
        // A write under way always ends: it is waited for however long it takes (a large
        // document), until the token cancels. Only new writes count against the limit.
        int writes = 0;
        while (_applying || _edits.NeedsApply)
        {
            if (_applying)
            {
                await Task.Delay(20, cancellationToken);
                continue;
            }
            if (writes++ >= 200) break;
            await ApplyAsync(cancellationToken);
        }
    }

    /// <summary>The id of the save whose bytes were handed out and not yet answered, or 0.</summary>
    public int PendingSave => _edits.PendingSave;

    /// <summary>The save ended: <paramref name="saved"/> when its bytes were written to the file. False when it is not the save in flight.</summary>
    public bool EndSave(ViewerSave save, bool saved)
    {
        ArgumentNullException.ThrowIfNull(save);
        return _edits.Answer(save.Id, saved);
    }

    /// <summary>
    /// The answer to save <paramref name="saveId"/> (<see cref="ViewerSave.Id"/>), for a viewer that
    /// hands the bytes to another party and gets back only the id. False when it is not the save in flight.
    /// </summary>
    public bool EndSave(int saveId, bool saved) => _edits.Answer(saveId, saved);
}
