using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Fonts;
using PdfViewer.Editing;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Annotations;
using PdfViewer.Web.Interop;

namespace PdfViewer.Web.Components;

/// <summary>
/// Edit Text: the page text edited in place, as the desktop app does. The toolbar's Edit Text reads
/// the shown pages' paragraphs (outlined on hover); a double-click or a double tap on one starts a
/// <see cref="ViewerTextEdit"/> (the desktop app's paragraph editor, with the engine's layout), whose
/// caret, selection and characters wwwroot/js/text-edit.js draws on the page, and the engine's
/// drawing of the edited area once typing pauses. A click elsewhere, Done or Ctrl+Enter writes the
/// edit (one text edit of the document, with its own undo); Esc drops it. The demo only: an embedded
/// viewer has no Edit Text.
/// </summary>
public sealed partial class Viewer
{
    /// <summary>The bundled families a text can be given (the fonts are in wwwroot/fonts).</summary>
    private static readonly string[] TextFamilies = ["Liberation Sans", "Liberation Serif", "Liberation Mono"];
    private static readonly double[] TextSizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 72];
    private const string EditFontDirectory = "/edit-fonts";

    /// <summary>How long typing must pause before the engine draws the edited area.</summary>
    private const int LiveDrawDelayMs = 250;

    private bool _textMode;
    private IJSObjectReference? _textModule;
    private Task<SystemFontCatalog?>? _editFonts;
    // The paragraphs and images of each page read, and the text revision they were read in.
    private readonly Dictionary<int, PdfEditablePage> _paragraphs = new();
    private int _paragraphsRevision = -1;
    private ViewerTextEdit? _textEdit;
    private CancellationTokenSource? _liveCts;
    private bool _textCommitting, _textBeginning;
    // Pages whose paragraphs are being read (one read per page at a time).
    private readonly HashSet<int> _paragraphsReading = new();
    // After a write: the paragraphs and images (as shown) the written paragraph reaches over, outlined until the next edit.
    private (int Page, IReadOnlyList<ViewerRect> Rects) _overlapNotes = (0, []);
    // Text edits made since the file was opened or last saved (the annotation session does not know them).
    private bool _textDirty;

    private bool CanEditText => !Embedded && _doc is { CanEditText: true };

    private bool ShowsTextToolbar => _textMode && _doc != null;

    // ---------------------------------------------------------------- the mode

    private async Task ToggleTextModeAsync()
    {
        if (_textMode)
        {
            if (!await CommitTextEditAsync()) return; // the edit stays open with its text
            _textMode = false;
            TextEditInterop.SetTextMode(false);
            _status = "Edit Text off";
            return;
        }
        if (_doc is not { } doc) return;
        if (!CanEditText)
        {
            _error = doc.TextEditRestriction ?? "The text of this document cannot be edited here.";
            return;
        }
        _textMode = true;
        // The pages take double-clicks for the paragraphs, not the annotation tools or links.
        if (_tool != Tool.Select) SetTool(Tool.Select);
        _selectedId = _editingId = null;
        ClearSelection();
        await EnsureTextModuleAsync();
        TextEditInterop.SetTextMode(true);
        _status = "Edit Text: double-click (or double-tap) a paragraph to edit it.";
        StateHasChanged();
        var fonts = await (_editFonts ??= LoadEditFontsAsync());
        if (_doc != doc) return;
        doc.EditFonts = fonts;
        await LoadParagraphsAsync();
    }

    private async Task EnsureTextModuleAsync()
    {
        if (_textModule != null) return;
        _textModule = await JS.InvokeAsync<IJSObjectReference>("import", "./js/text-edit.js?v=1");
        await _textModule.InvokeVoidAsync("initTextEdit", _self, "pages");
    }

    /// <summary>
    /// The bundled Liberation fonts for characters a document's fonts lack, and for a bold, italic or
    /// other family asked for: a browser has no installed fonts, so they are written to the runtime's
    /// in-memory file system once (fetched from this site only) and given to the engine.
    /// </summary>
    private async Task<SystemFontCatalog?> LoadEditFontsAsync()
    {
        if (!OperatingSystem.IsBrowser()) return null;
        try
        {
            Directory.CreateDirectory(EditFontDirectory);
            foreach (var family in new[] { "Sans", "Serif", "Mono" })
                foreach (var face in new[] { "Regular", "Bold", "Italic", "BoldItalic" })
                {
                    string file = $"Liberation{family}-{face}.ttf";
                    string path = Path.Combine(EditFontDirectory, file);
                    if (File.Exists(path)) continue;
                    if (await FetchBundledFontAsync(file, false, CancellationToken.None) is { Length: > 0 } data) File.WriteAllBytes(path, data);
                }
            return SystemFontCatalog.ForDirectory(EditFontDirectory).WithFamilyAliases(SystemFontCatalog.LiberationFamilyAliases);
        }
        catch (Exception ex) when (ex is IOException or JSException or UnauthorizedAccessException)
        {
            return null; // the document's own fonts only
        }
    }

    /// <summary>Reads the paragraphs of the pages in view (again after a text edit, undo or redo).</summary>
    private async Task LoadParagraphsAsync()
    {
        if (!_textMode || _doc is not { } doc) return;
        if (_paragraphsRevision != doc.TextRevision)
        {
            _paragraphs.Clear();
            _paragraphsRevision = doc.TextRevision;
        }
        foreach (int page in _visible.Append(_currentPage).Distinct().Where(p => p >= 1 && p <= doc.PageCount).ToList())
        {
            if (_paragraphs.ContainsKey(page) || !_paragraphsReading.Add(page)) continue;
            int revision = doc.TextRevision;
            try
            {
                var read = await doc.ReadParagraphsAsync(page);
                if (_doc != doc || doc.TextRevision != revision || !_textMode) return;
                _paragraphs[page] = read;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or IOException or PdfEngine.Exceptions.PdfException)
            {
                // Type names only, never document content.
                _status = $"Page {page}'s text cannot be edited ({ex.GetType().Name}).";
                _paragraphs[page] = new PdfEditablePage(page, [], []);
            }
            finally
            {
                _paragraphsReading.Remove(page);
            }
            StateHasChanged();
        }
    }

    /// <summary>The document changed or closed: Edit Text ends with nothing written.</summary>
    private void ResetTextEdit()
    {
        _liveCts?.Cancel();
        _textEdit?.Dispose();
        _textEdit = null;
        _textMode = false;
        _textDirty = false;
        _paragraphs.Clear();
        _paragraphsRevision = -1;
        _overlapNotes = (0, []);
        _editFonts = null;
        if (_textModule != null && OperatingSystem.IsBrowser()) TextEditInterop.SetTextMode(false);
    }

    // ---------------------------------------------------------------- what the pages show

    private ViewerRect ShownBounds(int page, PdfEngine.Geometry.PdfRect r) =>
        _doc!.Geometry[page - 1].ToShown(ViewerBox.Normalized(r.X, r.Y, r.X + r.Width, r.Y + r.Height));

    /// <summary>The paragraphs of a page to outline (those of the edit in progress are drawn by it).</summary>
    private IEnumerable<PdfEditableText> OutlinedParagraphs(int page) =>
        _textMode && _paragraphs.TryGetValue(page, out var read)
            ? read.Texts.Where(t => _textEdit is not { } e || e.PageNumber != page || !e.Covered.Contains(t.Id))
            : [];

    /// <summary>The paragraph's or image's box is reached over by the paragraph being edited.</summary>
    private bool IsOverlapped(int page, ViewerRect r)
    {
        var rects = _textEdit is { } e ? (e.PageNumber == page ? e.Overlapped : []) : _overlapNotes.Page == page ? _overlapNotes.Rects : [];
        return rects.Any(o => Math.Abs(o.X - r.X) < 0.01 && Math.Abs(o.Y - r.Y) < 0.01 && Math.Abs(o.Width - r.Width) < 0.01);
    }

    private IEnumerable<ViewerRect> OverlappedImages(int page) =>
        _paragraphs.TryGetValue(page, out var read) ? read.Images.Select(i => ShownBounds(page, i.Bounds)).Where(r => IsOverlapped(page, r)) : [];

    // ---------------------------------------------------------------- starting, pointer and keys (text-edit.js)

    [JSInvokable]
    public async Task OnTextBegin(int page, int id, double x, double y)
    {
        if (!_textMode || _doc is not { } doc) return;
        if (_textEdit is { } current && current.PageNumber == page && current.Covered.Contains(id))
        {
            OnTextPointer("down", page, x, y, 1, false);
            return;
        }
        // The paragraph as the outline clicked showed it (an outline of an older revision is gone: nothing to edit).
        var before = _paragraphs.TryGetValue(page, out var read) ? read.Texts.FirstOrDefault(t => t.Id == id) : null;
        if (before == null || _textBeginning) return;
        _textBeginning = true;
        try
        {
            await BeginTextEditAsync(doc, page, before, x, y);
        }
        finally
        {
            _textBeginning = false;
        }
    }

    private async Task BeginTextEditAsync(ViewerDocument doc, int page, PdfEditableText before, double x, double y)
    {
        if (!await CommitTextEditAsync()) return;
        if (_doc != doc || !_textMode) return;
        // After a write the ids are those of the new revision: the paragraph is found again by where it was.
        await LoadParagraphsAsync();
        if (!_paragraphs.TryGetValue(page, out var read)) return;
        var paragraph = read.Texts.FirstOrDefault(t => t.Id == before.Id && t.Text == before.Text)
                        ?? read.Texts.Where(t => Overlaps(t.Bounds, before.Bounds)).OrderBy(t => Distance(t.Bounds, before.Bounds)).FirstOrDefault();
        if (paragraph == null) return;
        _overlapNotes = (0, []);
        var edit = new ViewerTextEdit(doc, read, paragraph.Id);
        edit.Changed += () => OnTextEditChanged(edit);
        _textEdit = edit;
        _status = "Editing text: Enter for a new paragraph, Shift+Enter for a line break. Ctrl+Enter or a click elsewhere keeps the change, Esc drops it.";
        await edit.WhenLaidOutAsync();
        if (_textEdit != edit) return;
        var shown = doc.Pages[page - 1];
        edit.Editor.MoveTo(edit.HitTest(x * shown.Width, y * shown.Height));
        StateHasChanged();
    }

    private static bool Overlaps(PdfEngine.Geometry.PdfRect a, PdfEngine.Geometry.PdfRect b) =>
        Math.Min(a.X + a.Width, b.X + b.Width) > Math.Max(a.X, b.X) && Math.Min(a.Y + a.Height, b.Y + b.Height) > Math.Max(a.Y, b.Y);

    private static double Distance(PdfEngine.Geometry.PdfRect a, PdfEngine.Geometry.PdfRect b) =>
        Math.Abs(a.X - b.X) + Math.Abs(a.Y + a.Height - b.Y - b.Height);

    private int _dragAnchor;

    [JSInvokable]
    public void OnTextPointer(string phase, int page, double x, double y, int clicks, bool shift)
    {
        if (_textEdit is not { } edit || edit.PageNumber != page || _doc is not { } doc) return;
        var shown = doc.Pages[page - 1];
        int index = edit.HitTest(x * shown.Width, y * shown.Height);
        var editor = edit.Editor;
        if (phase == "move")
        {
            editor.Select(_dragAnchor, index);
            return;
        }
        switch (clicks)
        {
            case 2: editor.SelectWordAt(index); break;
            case >= 3: editor.SelectAll(); break;
            default: editor.MoveTo(index, shift); break;
        }
        _dragAnchor = editor.Anchor;
    }

    [JSInvokable]
    public Task OnTextOutside() => CommitTextEditAsync();

    [JSInvokable]
    public async Task OnTextCommand(string command)
    {
        if (_textEdit is not { } edit) return;
        switch (command)
        {
            case "commit": await CommitTextEditAsync(); break;
            case "cancel": CancelTextEdit(); break;
            case "cut": if (edit.Editor.HasSelection) edit.Editor.Insert(string.Empty); break;
        }
    }

    [JSInvokable]
    public void OnTextKey(string key, bool shift, bool ctrl)
    {
        if (_textEdit is not { } edit || !Enum.TryParse<EditorKey>(key, out var editorKey)) return;
        var modifiers = (shift ? EditorModifiers.Shift : EditorModifiers.None) | (ctrl ? EditorModifiers.Control : EditorModifiers.None);
        edit.Editor.HandleKey(editorKey, modifiers);
    }

    [JSInvokable]
    public void OnTextInput(string text) => _textEdit?.Editor.Type(text);

    [JSInvokable]
    public void OnTextPaste(string text) => _textEdit?.Editor.Insert(text);

    // ---------------------------------------------------------------- drawing

    /// <summary>The editor changed: text-edit.js draws it again, the formatting bar shows the look at the caret, and the engine draws the area once typing pauses.</summary>
    private void OnTextEditChanged(ViewerTextEdit edit)
    {
        if (_textEdit != edit || _doc is not { } doc) return;
        DrawTextEdit(edit, doc);
        ScheduleLiveDraw(edit);
        StateHasChanged();
    }

    // The zoom the edit was last drawn at: drawn again when it changes (the page's layer is resized).
    private double _textDrawnZoom;

    /// <summary>After a render: the paragraph being edited drawn again when the zoom changed.</summary>
    private void RedrawTextEditIfZoomed()
    {
        if (_textEdit is { } edit && _doc is { } doc && _textDrawnZoom != _zoom)
        {
            DrawTextEdit(edit, doc);
            ScheduleLiveDraw(edit);
        }
    }

    private void DrawTextEdit(ViewerTextEdit edit, ViewerDocument doc)
    {
        if (!OperatingSystem.IsBrowser() || _textModule == null) return;
        _textDrawnZoom = _zoom;
        var page = doc.Pages[edit.PageNumber - 1];
        var json = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(json))
        {
            w.WriteStartObject();
            w.WriteNumber("page", edit.PageNumber);
            w.WriteNumber("width", page.Width);
            w.WriteNumber("height", page.Height);
            w.WriteNumber("version", edit.Editor.Version);
            w.WriteBoolean("modified", edit.Editor.IsModified);
            w.WriteBoolean("night", _night);
            if (edit.Caret is { } c) { w.WriteStartArray("caret"); w.WriteNumberValue(c.X1); w.WriteNumberValue(c.Y1); w.WriteNumberValue(c.X2); w.WriteNumberValue(c.Y2); w.WriteEndArray(); }
            w.WriteStartArray("selection");
            foreach (var q in edit.Selection) { w.WriteStartArray(); foreach (var v in q) w.WriteNumberValue(v); w.WriteEndArray(); }
            w.WriteEndArray();
            var b = edit.EditBounds;
            w.WriteStartArray("backdrop"); w.WriteNumberValue(b.X); w.WriteNumberValue(b.Y); w.WriteNumberValue(b.Width); w.WriteNumberValue(b.Height); w.WriteEndArray();
            w.WriteStartArray("glyphs");
            foreach (var g in edit.Glyphs)
            {
                w.WriteStartArray();
                w.WriteStringValue(g.Text); w.WriteNumberValue(g.X); w.WriteNumberValue(g.Y); w.WriteNumberValue(g.Angle); w.WriteNumberValue(g.Look.Size);
                w.WriteStringValue(CssFamily(g.Look.FontFamily)); w.WriteBooleanValue(g.Look.Bold); w.WriteBooleanValue(g.Look.Italic);
                w.WriteStartArray(); w.WriteNumberValue(g.Look.Color.R); w.WriteNumberValue(g.Look.Color.G); w.WriteNumberValue(g.Look.Color.B); w.WriteEndArray();
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        TextEditInterop.SetTextEdit(Encoding.UTF8.GetString(json.WrittenSpan));
        TextEditInterop.SetTextSelection(edit.Editor.HasSelection ? edit.Editor.SelectedText.Replace(ParagraphEditor.Separator, '\n') : "");
    }

    /// <summary>The bundled family a canvas draws a family with (app.css has the Liberation faces).</summary>
    private static string CssFamily(string family)
    {
        string f = family.ToLowerInvariant();
        return f.Contains("mono") || f.Contains("courier") ? "Liberation Mono"
            : f.Contains("serif") && !f.Contains("sans") || f.Contains("times") || f.Contains("georgia") ? "Liberation Serif"
            : "Liberation Sans";
    }

    /// <summary>Draws the edited area with the engine once typing pauses; a newer change cancels the drawing on its way.</summary>
    private void ScheduleLiveDraw(ViewerTextEdit edit)
    {
        _liveCts?.Cancel();
        if (!edit.Editor.IsModified) return;
        var cts = new CancellationTokenSource();
        _liveCts = cts;
        _ = LiveDrawAsync(edit, cts.Token);
    }

    private async Task LiveDrawAsync(ViewerTextEdit edit, CancellationToken token)
    {
        try
        {
            await Task.Delay(LiveDrawDelayMs, token);
            if (_textEdit != edit || _textCommitting) return;
            var live = await edit.RenderLiveAsync(RenderScale, _night, token);
            if (token.IsCancellationRequested || _textEdit != edit || live is not { } drawn || drawn.Version != edit.Editor.Version) return;
            var a = drawn.Area;
            if (OperatingSystem.IsBrowser())
                TextEditInterop.SetTextLive(edit.PageNumber, drawn.Bitmap.Pixels, drawn.Bitmap.Width, drawn.Bitmap.Height, a.X, a.Y, a.Width, a.Height, drawn.Version);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The characters drawn from the layout stay. Type names only, never document content.
            _perf = $"The edited text could not be drawn by the engine ({ex.GetType().Name}).";
        }
    }

    // ---------------------------------------------------------------- ending an edit

    /// <summary>
    /// Writes the paragraph being edited, if any (one text edit, one undo step); nothing when it did
    /// not change. False when it could not be written: the edit then goes on, with its text.
    /// </summary>
    private async Task<bool> CommitTextEditAsync()
    {
        if (_textEdit is not { } edit || _doc is not { } doc) return true;
        if (_textCommitting) return false;
        _textCommitting = true;
        _liveCts?.Cancel();
        try
        {
            var result = await edit.CommitAsync();
            if (_textEdit != edit) return true;
            var overlapped = edit.Overlapped;
            EndTextEdit();
            if (result is { Written: true } written)
            {
                _textDirty = true;
                // What it reaches over stays outlined (those paragraphs and images are where they were).
                _overlapNotes = (edit.PageNumber, overlapped);
                _status = written.Warnings.Count > 0 ? "Text edited; some characters have no font."
                    : overlapped.Count > 0 ? "Text edited. It now reaches over the text or image outlined in orange: move one of them."
                    : "Text edited";
                OnTextWritten(doc);
            }
            else
            {
                _status = "Nothing changed";
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or IOException or PdfEngine.Exceptions.PdfException)
        {
            // The edit stays open with its text. Type names and the engine's reason, never document content.
            _error = $"The text edit could not be written: {ex.Message}";
            return false;
        }
        finally
        {
            _textCommitting = false;
            StateHasChanged();
        }
    }

    private void CancelTextEdit()
    {
        if (_textEdit == null) return;
        EndTextEdit();
        _status = "Text edit dropped";
        StateHasChanged();
    }

    private void EndTextEdit()
    {
        _liveCts?.Cancel();
        _textEdit?.Dispose();
        _textEdit = null;
        if (OperatingSystem.IsBrowser() && _textModule != null) TextEditInterop.SetTextEdit(null);
    }

    /// <summary>The document's text changed (an edit, undo or redo): the pages are drawn again from it and its paragraphs read again.</summary>
    private void OnTextWritten(ViewerDocument doc)
    {
        if (_doc != doc) return;
        _cache.Clear();
        _drawn.Clear();
        _failed.Clear();
        _thumbsDrawn.Clear();
        _paragraphs.Clear();
        _ = PumpAsync();
        _ = LoadParagraphsAsync();
    }

    private async Task UndoTextAsync(bool redo)
    {
        if (_doc is not { } doc) return;
        if (_textEdit != null)
        {
            // While a paragraph is edited, the toolbar's undo is its typing undo.
            if (redo) _textEdit.Editor.Redo(); else _textEdit.Editor.Undo();
            return;
        }
        if (!(redo ? await doc.RedoTextEditAsync() : await doc.UndoTextEditAsync())) return;
        _textDirty = true;
        _overlapNotes = (0, []);
        _status = redo ? "Text edit made again" : "Text edit undone";
        OnTextWritten(doc);
        StateHasChanged();
    }

    private bool CanUndoText => _textEdit?.Editor.CanUndo ?? _doc?.CanUndoTextEdit == true;
    private bool CanRedoText => _textEdit?.Editor.CanRedo ?? _doc?.CanRedoTextEdit == true;

    // ---------------------------------------------------------------- the formatting bar

    private TextFormat CurrentTextLook => _textEdit?.Editor.CurrentLook() ?? TextFormat.None;

    private void FormatText(TextFormat format)
    {
        _textEdit?.Editor.Format(format);
        RefocusTextSink();
    }

    private void ToggleTextBold()
    {
        _textEdit?.Editor.ToggleBold();
        RefocusTextSink();
    }

    private void ToggleTextItalic()
    {
        _textEdit?.Editor.ToggleItalic();
        RefocusTextSink();
    }

    private void AlignText(PdfTextAlignment alignment)
    {
        _textEdit?.Editor.SetAlignment(alignment);
        RefocusTextSink();
    }

    private void NewParagraphBelow()
    {
        _textEdit?.Editor.NewParagraphBelow();
        RefocusTextSink();
    }

    private void PickTextFamily(ChangeEventArgs e)
    {
        if (e.Value is string family && TextFamilies.Contains(family)) FormatText(new TextFormat(FontFamily: family));
    }

    private void PickTextSize(ChangeEventArgs e)
    {
        if (double.TryParse(e.Value as string, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) && size is >= 1 and <= 1000)
            FormatText(new TextFormat(Size: size));
    }

    private void PickTextColor(string hex)
    {
        if (hex.Length == 7 && hex[0] == '#'
            && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            FormatText(new TextFormat(Color: new TextRgb(((rgb >> 16) & 255) / 255.0, ((rgb >> 8) & 255) / 255.0, (rgb & 255) / 255.0)));
    }

    private string TextSizeValue => CurrentTextLook.Size is { } s ? Math.Round(s, 1).ToString(CultureInfo.InvariantCulture) : "";

    private string TextFamilyValue => CurrentTextLook.FontFamily is { } f ? CssFamily(f) : "";

    private void RefocusTextSink()
    {
        if (OperatingSystem.IsBrowser() && _textModule != null) TextEditInterop.FocusTextSink();
    }
}
