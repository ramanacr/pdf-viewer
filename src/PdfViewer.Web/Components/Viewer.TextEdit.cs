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
using PdfViewer.Web.Engine.Embed;
using PdfViewer.Web.Interop;

namespace PdfViewer.Web.Components;

/// <summary>
/// Edit Text: the page text edited in place, as the desktop app does. The toolbar's Edit Text reads
/// the shown pages' paragraphs (outlined on hover); a double-click or a double tap on one starts a
/// <see cref="ViewerTextEdit"/> (the desktop app's paragraph editor, with the engine's layout), whose
/// caret, selection and characters wwwroot/js/text-edit.js draws on the page, and the engine's
/// drawing of the edited area once typing pauses. A click elsewhere, Done or Ctrl+Enter writes the
/// edit (one text edit of the document, with its own undo); Esc drops it. An embedded viewer has
/// Edit Text when the host page's config turns it on (enableTextEditing), and tells the page of
/// each edit written, undone or made again (TEXT_EDITED).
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
    // Reads of a page's paragraphs in flight (one per page, awaited by whoever needs the page).
    private readonly Dictionary<int, Task> _paragraphReads = new();
    // A double-click or double tap waiting for the write in flight (or the start before it): its page and point (fractions).
    private (int Page, double X, double Y)? _pendingBegin;
    // After a write: the paragraphs and images (as shown) the written paragraph reaches over, outlined until the next edit.
    private (int Page, IReadOnlyList<ViewerRect> Rects) _overlapNotes = (0, []);
    // Text edits made since the file was opened or last saved (the annotation session does not know them).
    private bool _textDirty;

    /// <summary>Edit Text: always in the demo; in a host page when its config has enableTextEditing (full toolbar modes) and the file is not read-only.</summary>
    private bool CanEditText => (!Embedded || ShowsEditTextButton && !_openReadOnly) && _doc is { CanEditText: true };

    /// <summary>The toolbar has the Edit Text button (disabled when this document's text cannot be edited).</summary>
    private bool ShowsEditTextButton => !Embedded || _config.HasTextEditing;

    private bool ShowsTextToolbar => _textMode && _doc != null;

    // ---------------------------------------------------------------- the mode

    private async Task ToggleTextModeAsync()
    {
        if (_textMode)
        {
            if (!await CommitTextEditAsync()) return; // the edit stays open with its text
            _textMode = false;
            TextEditInterop.SetTextMode(false);
            _status = T("Edit Text off");
            return;
        }
        if (_doc is not { } doc) return;
        if (!CanEditText)
        {
            _error = T(doc.TextEditRestriction ?? "The text of this document cannot be edited here.");
            return;
        }
        _textMode = true;
        // The pages take double-clicks for the paragraphs, not the annotation tools or links.
        if (_tool != Tool.Select) SetTool(Tool.Select);
        _selectedId = _editingId = null;
        ClearSelection();
        await EnsureTextModuleAsync();
        TextEditInterop.SetTextMode(true);
        _status = T("Edit Text: double-click (or double-tap) a paragraph to edit it.");
        StateHasChanged();
        var fonts = await (_editFonts ??= LoadEditFontsAsync());
        if (_doc != doc) return;
        doc.EditFonts = fonts;
        await LoadParagraphsAsync();
    }

    private async Task EnsureTextModuleAsync()
    {
        if (_textModule != null) return;
        _textModule = await JS.InvokeAsync<IJSObjectReference>("import", "./js/text-edit.js?v=4");
        await _textModule.InvokeVoidAsync("initTextEdit", _self, "pages", T("Paragraph text"));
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
        foreach (int page in _visible.Append(_currentPage).Distinct().Where(p => p >= 1 && p <= doc.PageCount).ToList())
        {
            await EnsureParagraphsAsync(doc, page);
            if (_doc != doc || !_textMode) return;
        }
    }

    /// <summary>A page's paragraphs in the current text revision: read now, or the read in flight awaited.</summary>
    private Task EnsureParagraphsAsync(ViewerDocument doc, int page)
    {
        if (_paragraphsRevision != doc.TextRevision)
        {
            _paragraphs.Clear();
            _paragraphReads.Clear();
            _paragraphsRevision = doc.TextRevision;
        }
        if (_paragraphs.ContainsKey(page)) return Task.CompletedTask;
        if (_paragraphReads.TryGetValue(page, out var reading)) return reading;
        var read = ReadParagraphsAsync(doc, page, doc.TextRevision);
        _paragraphReads[page] = read;
        return read;
    }

    private async Task ReadParagraphsAsync(ViewerDocument doc, int page, int revision)
    {
        try
        {
            var read = await doc.ReadParagraphsAsync(page);
            if (_doc != doc || doc.TextRevision != revision || _paragraphsRevision != revision) return;
            _paragraphs[page] = read;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or IOException or PdfEngine.Exceptions.PdfException)
        {
            // Type names only, never document content.
            _status = T("The text of page {0} cannot be edited ({1}).", page, ex.GetType().Name);
            if (_paragraphsRevision == revision) _paragraphs[page] = new PdfEditablePage(page, [], []);
        }
        finally
        {
            if (_paragraphsRevision == revision) _paragraphReads.Remove(page);
        }
        StateHasChanged();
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
        _paragraphReads.Clear();
        _paragraphsRevision = -1;
        _pendingBegin = null;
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

    /// <summary>Ends Edit Text for good (the viewer goes away): its script lets go of the page, and nothing is drawn or written.</summary>
    private async Task DisposeTextEditAsync()
    {
        _liveCts?.Cancel();
        _textEdit?.Dispose();
        _textEdit = null;
        _textMode = false;
        if (_textModule is not { } module) return;
        _textModule = null;
        try
        {
            await module.InvokeVoidAsync("disposeTextEdit");
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>The paragraph's or image's box is reached over by the paragraph being edited.</summary>
    private bool IsOverlapped(int page, ViewerRect r)
    {
        var rects = _textEdit is { } e ? (e.PageNumber == page ? e.Overlapped : []) : _overlapNotes.Page == page ? _overlapNotes.Rects : [];
        return rects.Any(o => Math.Abs(o.X - r.X) < 0.01 && Math.Abs(o.Y - r.Y) < 0.01 && Math.Abs(o.Width - r.Width) < 0.01);
    }

    private IEnumerable<ViewerRect> OverlappedImages(int page) =>
        _paragraphs.TryGetValue(page, out var read) ? read.Images.Select(i => ShownBounds(page, i.Bounds)).Where(r => IsOverlapped(page, r)) : [];

    // ---------------------------------------------------------------- starting, pointer and keys (text-edit.js)

    /// <summary>
    /// A double-click or double tap on a paragraph (at x, y, fractions of the page): its edit starts,
    /// after the one in progress is written. A start that comes while a write or another start is
    /// under way waits for it; the paragraph is then found by the point, in the revision written.
    /// </summary>
    [JSInvokable]
    public Task OnTextBegin(int page, int id, double x, double y)
    {
        if (!_textMode || _doc == null) return Task.CompletedTask;
        _pendingBegin = (page, x, y);
        return _textBeginning || _textCommitting ? Task.CompletedTask : RunPendingBeginsAsync();
    }

    private async Task RunPendingBeginsAsync()
    {
        if (_textBeginning) return;
        _textBeginning = true;
        try
        {
            while (_pendingBegin is var (page, x, y) && _doc is { } doc && _textMode)
            {
                _pendingBegin = null;
                await BeginTextEditAsync(doc, page, x, y);
            }
        }
        finally
        {
            _textBeginning = false;
            _pendingBegin = null;
        }
    }

    private async Task BeginTextEditAsync(ViewerDocument doc, int page, double x, double y)
    {
        var shown = doc.Pages[page - 1];
        double sx = x * shown.Width, sy = y * shown.Height;
        if (_textEdit is { } current && current.PageNumber == page && Contains(current.EditBounds, sx, sy))
        {
            OnTextPointer("down", page, x, y, 1, false);
            return;
        }
        if (!await CommitTextEditAsync()) return;
        if (_doc != doc || !_textMode) return;
        // After a write the ids are those of the new revision: the paragraph is found by the point.
        await EnsureParagraphsAsync(doc, page);
        if (_doc != doc || !_textMode || !_paragraphs.TryGetValue(page, out var read)) return;
        if (ViewerTextEdit.ParagraphAt(read, doc.Geometry[page - 1], sx, sy) is not { } paragraph) return;
        _overlapNotes = (0, []);
        var edit = new ViewerTextEdit(doc, read, paragraph.Id);
        edit.Changed += () => OnTextEditChanged(edit);
        _textEdit = edit;
        _status = T("Editing text: Enter for a new paragraph, Shift+Enter for a line break. Ctrl+Enter or a click elsewhere keeps the change, Esc drops it.");
        if (OperatingSystem.IsBrowser()) TextEditInterop.FocusTextSink();
        await edit.WhenLaidOutAsync();
        if (_textEdit != edit) return;
        edit.Editor.MoveTo(edit.HitTest(sx, sy));
        StateHasChanged();
    }

    private static bool Contains(ViewerRect r, double x, double y) => x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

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
        // While the edit is written, nothing more goes into it (it is not lost: it would not be written).
        if (_textEdit is not { } edit || _textCommitting) return;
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
        if (_textEdit is not { } edit || _textCommitting || !Enum.TryParse<EditorKey>(key, out var editorKey)) return;
        var modifiers = (shift ? EditorModifiers.Shift : EditorModifiers.None) | (ctrl ? EditorModifiers.Control : EditorModifiers.None);
        edit.Editor.HandleKey(editorKey, modifiers);
    }

    [JSInvokable]
    public void OnTextInput(string text)
    {
        if (!_textCommitting) _textEdit?.Editor.Type(text);
    }

    [JSInvokable]
    public void OnTextPaste(string text)
    {
        if (!_textCommitting) _textEdit?.Editor.Insert(text);
    }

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
            // The look typed text takes (an input method's composition is drawn in it).
            var typing = edit.Editor.CurrentLook();
            var p = edit.Paragraph;
            var colour = typing.Color ?? TextRgb.From(p.Color);
            w.WriteStartArray("typing");
            w.WriteNumberValue(typing.Size ?? p.FontSize);
            w.WriteStringValue(CssFamily(typing.FontFamily ?? p.FontFamily ?? p.FontName));
            w.WriteBooleanValue(typing.Bold ?? p.Bold);
            w.WriteBooleanValue(typing.Italic ?? p.Italic);
            w.WriteStartArray(); w.WriteNumberValue(colour.R); w.WriteNumberValue(colour.G); w.WriteNumberValue(colour.B); w.WriteEndArray();
            w.WriteEndArray();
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
        _status = T("Writing the text edit…");
        StateHasChanged();
        try
        {
            var result = await edit.CommitAsync();
            if (_textEdit != edit) return true;
            var overlapped = edit.Overlapped;
            EndTextEdit();
            if (result is { Written: true } written)
            {
                _textDirty = true;
                EmitTextEdited("edit", edit.PageNumber);
                // What it reaches over stays outlined (those paragraphs and images are where they were).
                _overlapNotes = (edit.PageNumber, overlapped);
                _status = written.Warnings.Count > 0 ? T("Text edited; some characters have no font.")
                    : overlapped.Count > 0 ? T("Text edited. It now reaches over the text or image outlined in orange: move one of them.")
                    : T("Text edited");
                OnTextWritten(doc);
            }
            else
            {
                _status = T("Nothing changed");
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or IOException or PdfEngine.Exceptions.PdfException)
        {
            // The edit stays open with its text. Type names and the engine's reason, never document content.
            _error = T("The text edit could not be written: {0}", T(ex.Message));
            return false;
        }
        finally
        {
            _textCommitting = false;
            StateHasChanged();
            // A double-click that came while it was written: its edit starts now.
            if (_pendingBegin != null && !_textBeginning) _ = RunPendingBeginsAsync();
        }
    }

    private void CancelTextEdit()
    {
        if (_textEdit == null) return;
        EndTextEdit();
        _status = T("Text edit dropped");
        StateHasChanged();
    }

    private void EndTextEdit()
    {
        _liveCts?.Cancel();
        _textEdit?.Dispose();
        _textEdit = null;
        if (OperatingSystem.IsBrowser() && _textModule != null)
        {
            TextEditInterop.SetTextEdit(null);
            // The field keeps the focus for a paragraph double-clicked while this one was written.
            if (_pendingBegin == null) TextEditInterop.BlurTextSink();
        }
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
        ForgetSelection();   // the text as it was: selections, and what a screen reader reads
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
        EmitTextEdited(redo ? "redo" : "undo", null);
        _overlapNotes = (0, []);
        _status = redo ? T("Text edit made again") : T("Text edit undone");
        OnTextWritten(doc);
        StateHasChanged();
    }

    /// <summary>TEXT_EDITED: the page of an edit written (an undo or redo of the whole document has none). Never the text.</summary>
    private void EmitTextEdited(string action, int? page) => Emit(EmbedEvents.TextEdited, w =>
    {
        w.WriteString("action", action);
        if (page is int p) w.WriteNumber("pageNumber", p);
        else w.WriteNull("pageNumber");
    });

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
