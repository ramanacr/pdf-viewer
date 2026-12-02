using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfEngine.Geometry;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Fonts;

namespace PdfViewer.ViewModels;

public partial class MainViewModel
{
    /// <summary>Text and images of the pages can be selected, edited, moved, resized and deleted.</summary>
    [ObservableProperty]
    private bool _isEditingContent;

    /// <summary>The next click on a page starts a new text box there.</summary>
    [ObservableProperty]
    private bool _isAddingText;

    [ObservableProperty]
    private ContentEditItem? _selectedEditItem;

    /// <summary>How new text looks.</summary>
    [ObservableProperty]
    private PdfTextFormat _newTextFormat = new("Arial", 12);

    /// <summary>Chooses an image file (null when cancelled). Set by the window; tests replace it.</summary>
    public Func<string?>? PickImageFileFunc { get; set; }

    /// <summary>Where installed fonts come from (tests use a fixed folder).</summary>
    public SystemFontCatalog? EditFontCatalog { get; set; }

    /// <summary>The paragraph being edited on the page, if any.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private ParagraphEditSession? _activeTextEdit;

    /// <summary>The clipboard paragraph editing cuts, copies and pastes with (tests replace it).</summary>
    public Editing.ITextClipboard TextClipboard { get; set; } = new Services.WpfTextClipboard();

    private readonly System.Threading.SemaphoreSlim _editDocLock = new(1, 1);
    private byte[]? _editDocBytes;
    private PdfVectorDocument? _editDoc;

    private async Task ReleaseEditDocumentAsync()
    {
        await _editDocLock.WaitAsync();
        try
        {
            _editDoc?.Dispose();
            _editDoc = null;
            _editDocBytes = null;
        }
        finally
        {
            _editDocLock.Release();
        }
    }

    /// <summary>Runs <paramref name="work"/> on the current revision, opened once per revision.</summary>
    internal async Task<T> WithEditDocumentAsync<T>(Func<PdfVectorDocument, byte[], T> work)
    {
        byte[] bytes = _docService.CurrentBytes ?? throw new InvalidOperationException("No document is open.");
        await _editDocLock.WaitAsync();
        try
        {
            if (_editDoc == null || !ReferenceEquals(_editDocBytes, bytes))
            {
                _editDoc?.Dispose();
                _editDoc = null;
                _editDoc = await PdfVectorDocument.OpenAsync(bytes, _docService.CurrentFilePath, password: _openPassword);
                _editDocBytes = bytes;
            }
            var doc = _editDoc;
            return await Task.Run(() => work(doc, bytes));
        }
        finally
        {
            _editDocLock.Release();
        }
    }
    private bool _signedEditConfirmed;

    /// <summary>The revision shown now (tests read it).</summary>
    internal byte[]? CurrentDocumentBytes() => _docService.CurrentBytes;

    partial void OnIsEditingContentChanged(bool value)
    {
        if (value)
        {
            if (WhyCannotEditContent() is { } reason)
            {
                StatusText = reason;
                ShowAlert(reason, "Edit Text & Images", MessageBoxButton.OK, MessageBoxImage.Information);
                IsEditingContent = false;
                return;
            }
            ActiveAnnotationTool = null;
            IsPlacingSignature = false;
            IsMarkingRedaction = false;
            ClearSelection();
            StatusText = "Editing text and images: click a paragraph or image to select it, double-click text to edit it, drag to move. Esc to finish.";
            _ = RenderVisiblePagesAsync(); // reads the shown pages' paragraphs and images
        }
        else
        {
            CancelTextEdit();
            IsAddingText = false;
            SelectedEditItem = null;
            foreach (var page in Pages)
            {
                page.EditItems.Clear();
                page.EditItemsLoaded = false;
            }
            _ = ReleaseEditDocumentAsync();
            StatusText = "Finished editing text and images.";
        }
    }

    partial void OnIsAddingTextChanged(bool value)
    {
        if (value) StatusText = "Click where the new text should start.";
    }

    partial void OnSelectedEditItemChanged(ContentEditItem? oldValue, ContentEditItem? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null) newValue.IsSelected = true;
    }

    private string? WhyCannotEditContent()
    {
        if (!IsDocumentLoaded || _docService.CurrentBytes == null) return "Open a document first.";
        if (!DocumentPermissions.CanModify) return "This document's security settings do not allow editing its text and images.";
        if (_docService.IsDecryptedCopy) return "This document is encrypted for specific recipients; save an unencrypted copy to edit it.";
        return null;
    }

    [RelayCommand]
    public void ToggleContentEditing() => IsEditingContent = !IsEditingContent;

    [RelayCommand]
    public void BeginAddText()
    {
        if (!IsEditingContent) IsEditingContent = true;
        if (IsEditingContent) IsAddingText = true;
    }

    // ------------------------------------------------------------------ reading the pages

    /// <summary>Reads a page's paragraphs and images for the edit layer (once per revision).</summary>
    public Task EnsureEditItemsAsync(PageViewModel page)
    {
        if (!IsEditingContent || _docService.CurrentBytes == null) return Task.CompletedTask;
        if (page.EditItemsLoaded) return page.EditItemsTask ?? Task.CompletedTask;
        page.EditItemsLoaded = true;
        return page.EditItemsTask = LoadEditItemsAsync(page);
    }

    private async Task LoadEditItemsAsync(PageViewModel page)
    {
        try
        {
            var fonts = EditFontCatalog ?? SystemFontCatalog.Installed;
            var (model, crop) = await WithEditDocumentAsync((doc, _) => (PdfContentEditor.Read(doc, page.PageNumber, fonts), doc.PageTree.Pages[page.PageNumber - 1].CropBox));
            if (!IsEditingContent) return;
            page.EditItems.Clear();
            foreach (var t in model.Texts)
                page.EditItems.Add(new ContentEditItem
                {
                    Kind = ContentEditKind.Text, Id = t.Id, PageNumber = page.PageNumber, Bounds = Normalize(t.Bounds, crop), CropBox = crop,
                    Text = t.Text, Runs = t.Runs, FontName = t.FontName, FontFamily = t.FontFamily, FontSize = t.FontSize, LineSpacing = t.LineSpacing,
                    Bold = t.Bold, Italic = t.Italic, Alignment = t.Alignment, AngleDegrees = t.AngleDegrees, Vertical = t.Vertical, LineCount = t.LineBounds.Count,
                    Color = Color.FromRgb(Byte(t.Color[0]), Byte(t.Color[1]), Byte(t.Color[2])),
                });
            foreach (var i in model.Images)
                page.EditItems.Add(new ContentEditItem
                {
                    Kind = ContentEditKind.Image, Id = i.Id, PageNumber = page.PageNumber, Bounds = Normalize(i.Bounds, crop), CropBox = crop,
                    PixelWidth = i.PixelWidth, PixelHeight = i.PixelHeight,
                });
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or System.IO.IOException)
        {
            StatusText = $"Page {page.PageNumber} cannot be edited: {ex.Message}";
        }
    }

    private static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    /// <summary>A user-space box normalized to the unrotated crop box, top-left origin.</summary>
    internal static Rect Normalize(PdfRect r, PdfRect crop) =>
        new((r.X - crop.X) / crop.Width, 1 - (r.Y + r.Height - crop.Y) / crop.Height, r.Width / crop.Width, r.Height / crop.Height);

    private Task<PdfRect> CropOfAsync(int pageNumber) => WithEditDocumentAsync((doc, _) => doc.PageTree.Pages[pageNumber - 1].CropBox);

    // ------------------------------------------------------------------ edits

    /// <summary>A paragraph's new text (it reflows in its width and keeps its fonts and colours).</summary>
    public Task<bool> CommitTextEditAsync(ContentEditItem item, string newText)
    {
        if (item.Kind != ContentEditKind.Text || newText == item.Text) return Task.FromResult(false);
        return ApplyContentEditsAsync(new PdfContentEdit[] { new PdfReplaceText(item.PageNumber, item.Id, newText) },
            newText.Trim().Length == 0 ? "Deleted the paragraph." : "Edited the text.", newText.Trim().Length == 0 ? "Delete Paragraph" : "Edit Text");
    }

    /// <summary>
    /// Starts editing a paragraph on the page (any paragraph being edited is dropped first: commit it
    /// before). Null when it is not a paragraph of a shown page, or while a commit is being written
    /// (<see cref="BeginTextEditAsync"/> waits for it).
    /// </summary>
    public ParagraphEditSession? BeginTextEdit(ContentEditItem item)
    {
        if (item.Kind != ContentEditKind.Text || !IsEditingContent || item.PageNumber < 1 || item.PageNumber > Pages.Count || _pendingCommit != null)
            return null;
        CancelTextEdit();
        var live = new Services.LiveParagraphRenderer(ApplySpeculativelyAsync, _docService, _openPassword);
        var session = new ParagraphEditSession(this, item, Pages[item.PageNumber - 1], TextClipboard, live) { BeganOn = _docService.CurrentBytes };
        ActiveTextEdit = session;
        SelectedEditItem = item;
        StatusText = "Editing text: Ctrl+B bold, Ctrl+I italic, Ctrl+Z undo typing. Ctrl+Enter or click elsewhere to keep the change, Esc to cancel.";
        return session;
    }

    /// <summary>
    /// Starts editing a paragraph once the edit being written (if any) has landed: the paragraph is
    /// then looked up again in the new revision (its id may have changed), by where it is.
    /// </summary>
    public async Task<ParagraphEditSession?> BeginTextEditAsync(ContentEditItem item)
    {
        if (_pendingCommit is { } pending)
        {
            try
            {
                await pending;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Reported by whoever started the commit; the paragraph is looked up again all the same.
            }
            if (await CurrentItemAsync(item) is not { } current) return null;
            item = current;
        }
        return BeginTextEdit(item);
    }

    /// <summary>The paragraph of the shown revision where <paramref name="item"/> (perhaps of an earlier revision) is: itself, or the text item it overlaps most nearly.</summary>
    private async Task<ContentEditItem?> CurrentItemAsync(ContentEditItem item)
    {
        if (item.PageNumber < 1 || item.PageNumber > Pages.Count) return null;
        var page = Pages[item.PageNumber - 1];
        await EnsureEditItemsAsync(page);
        if (page.EditItems.Contains(item)) return item;
        var centre = new Point(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2);
        return page.EditItems
            .Where(i => i.Kind == ContentEditKind.Text && i.Bounds.IntersectsWith(item.Bounds))
            .OrderBy(i => (new Point(i.Bounds.X + i.Bounds.Width / 2, i.Bounds.Y + i.Bounds.Height / 2) - centre).Length)
            .FirstOrDefault();
    }

    // The paragraph edit being written, while it is.
    private Task<bool>? _pendingCommit;

    /// <summary>A paragraph's edit is being written (the page's items are read again when it lands).</summary>
    public bool IsWritingTextEdit => _pendingCommit != null;

    /// <summary>
    /// Ends a paragraph's edit and writes it: one revision (one undo step), or none when nothing
    /// changed. When the write is declined (a signed document) or fails, the edit stays open with
    /// its text, so nothing typed is lost.
    /// </summary>
    public async Task<bool> CommitTextEditAsync(ParagraphEditSession session)
    {
        if (!ReferenceEquals(ActiveTextEdit, session)) return false;
        var editor = session.Editor;
        if (!editor.IsModified)
        {
            ActiveTextEdit = null;
            session.Dispose();
            StatusText = "Finished editing the paragraph; nothing changed.";
            return false;
        }
        if (!ConfirmSignedEdit())
        {
            StatusText = "The paragraph is still being edited: Esc drops the change.";
            return false;
        }
        var write = WriteTextEditAsync(session);
        _pendingCommit = write;
        try
        {
            return await write;
        }
        finally
        {
            if (ReferenceEquals(_pendingCommit, write)) _pendingCommit = null;
        }
    }

    private async Task<bool> WriteTextEditAsync(ParagraphEditSession session)
    {
        var editor = session.Editor;
        var edit = editor.ToEdit(session.Item.PageNumber);
        bool deleted = edit.NewText.Trim().Length == 0;
        // One step in the history for all of it: the typing, the splits, the joins.
        var (description, undoName) = deleted ? ("Deleted the paragraph.", "Delete Paragraph")
            : edit.Joins != null ? ("Joined the paragraphs.", "Join Paragraphs")
            : edit.NewText.Contains(Editing.ParagraphEditor.Separator) ? ("Split the paragraph.", "Split Paragraph")
            : editor.IsTextModified ? ("Edited the text.", "Edit Text")
            : ("Formatted the text.", "Format Text");
        var laidOut = session.LaidOutBounds;
        var before = session.Paragraphs.ToList();
        ActiveTextEdit = null; // the page shows the edit as written from here on
        EditOutcome outcome;
        try
        {
            outcome = await ApplyContentEditsCoreAsync(new PdfContentEdit[] { edit }, description, undoName);
        }
        catch
        {
            _pendingCommit = null;
            Reopen(session);
            throw;
        }
        // Landed: whoever waits for it (a new edit) may begin before this task's other awaiters run.
        _pendingCommit = null;
        if (outcome == EditOutcome.Refused) Reopen(session);
        else session.Dispose();
        if (outcome == EditOutcome.Applied && laidOut is { } bounds && !deleted) MarkOverlaps(session.Item.PageNumber, bounds, before, edit.NewText);
        return outcome == EditOutcome.Applied;
    }

    /// <summary>
    /// After a paragraph edit is written: outlines the paragraphs and images of the new revision that
    /// the written paragraph (laid out over <paramref name="written"/>) now reaches over, where the
    /// paragraphs it was made from (<paramref name="before"/>) did not. <paramref name="writtenText"/> is
    /// the text written, its paragraphs split by <see cref="PdfContentEditor.ParagraphSeparator"/>.
    /// </summary>
    private void MarkOverlaps(int pageNumber, PdfRect written, IReadOnlyList<ContentEditItem> before, string writtenText)
    {
        if (pageNumber < 1 || pageNumber > Pages.Count) return;
        var items = Pages[pageNumber - 1].EditItems;
        // The written paragraphs are the new revision's paragraphs that read back as part of the written
        // text and lie in the laid-out area. Another paragraph wholly inside that area is not one of them:
        // the edit grew over it.
        string writtenWords = Words(writtenText);
        var writtenParagraphs = writtenText.Split(PdfContentEditor.ParagraphSeparator).Select(Words).ToHashSet(StringComparer.Ordinal);
        bool Inside(ContentEditItem i)
        {
            // A paragraph written as it reads back, or a long enough part of the written text (a short
            // label elsewhere on the page could be found in it by chance).
            if (i.Kind != ContentEditKind.Text || Words(i.Text) is not { Length: > 0 } words) return false;
            if (!writtenParagraphs.Contains(words) && (words.Length < 12 || !writtenWords.Contains(words, StringComparison.Ordinal))) return false;
            var box = ToUserSpaceRect(i.Bounds, i.CropBox);
            double w = Math.Min(written.X + written.Width, box.X + box.Width) - Math.Max(written.X, box.X);
            double h = Math.Min(written.Y + written.Height, box.Y + box.Height) - Math.Max(written.Y, box.Y);
            return w > 0 && h > 0 && w * h >= 0.8 * box.Width * box.Height;
        }
        var overlapped = ParagraphEditSession.OverlappedBy(written, before, items.Where(i => !Inside(i))).ToList();
        foreach (var item in overlapped) item.IsOverlapped = true;
        if (overlapped.Count > 0)
            StatusText += " It now reaches over the text or image outlined in orange below it: move one of them.";
    }

    /// <summary>Text with its paragraph and line breaks and runs of white space as single spaces, to compare what reads back with what was written.</summary>
    private static string Words(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>An edit that could not be written goes on, unless another one began meanwhile.</summary>
    private void Reopen(ParagraphEditSession session)
    {
        if (ActiveTextEdit == null && IsEditingContent && ReferenceEquals(_docService.CurrentBytes, session.BeganOn)) ActiveTextEdit = session;
        else session.Dispose();
    }

    /// <summary>
    /// Writes the paragraph being edited, if any, before the document is saved, so Save keeps
    /// what is on the screen. False when there was no edit or it changed nothing.
    /// </summary>
    internal Task<bool> CommitActiveTextEditAsync() =>
        ActiveTextEdit is { } session ? CommitTextEditAsync(session) : _pendingCommit ?? Task.FromResult(false);

    /// <summary>Drops the paragraph's edit: the page stays as it is.</summary>
    public void CancelTextEdit()
    {
        if (ActiveTextEdit is not { } session) return;
        ActiveTextEdit = null;
        session.Dispose();
        StatusText = "Cancelled the text edit.";
    }

    /// <summary>The engine's layout of a paragraph edit on the shown revision (nothing is written).</summary>
    internal Task<PdfTextPreview> PreviewTextAsync(PdfReplaceText edit)
    {
        var fonts = EditFontCatalog ?? SystemFontCatalog.Installed;
        return WithEditDocumentAsync((doc, _) => PdfContentEditor.Preview(doc, edit, new PdfContentEditOptions { Fonts = fonts }));
    }

    /// <summary>The shown revision with an edit made, for drawing it while it is typed: no revision is recorded.</summary>
    private Task<byte[]> ApplySpeculativelyAsync(PdfReplaceText edit)
    {
        var fonts = EditFontCatalog ?? SystemFontCatalog.Installed;
        return WithEditDocumentAsync((doc, bytes) => PdfContentEditor.Apply(doc, bytes, new PdfContentEdit[] { edit }, new PdfContentEditOptions { Fonts = fonts }).Bytes);
    }

    /// <summary>Moves a paragraph or image by a distance normalized to the unrotated page.</summary>
    public async Task<bool> MoveEditItemAsync(ContentEditItem item, Vector delta)
    {
        if (Math.Abs(delta.X) < 1e-6 && Math.Abs(delta.Y) < 1e-6) return false;
        var crop = await CropOfAsync(item.PageNumber);
        var t = PdfMatrix.CreateTranslation(delta.X * crop.Width, -delta.Y * crop.Height);
        return await ApplyContentEditsAsync(new PdfContentEdit[] { new PdfTransformContent(item.PageNumber, Target(item), item.Id, t) },
            item.Kind == ContentEditKind.Text ? "Moved the paragraph." : "Moved the image.", item.Kind == ContentEditKind.Text ? "Move Paragraph" : "Move Image");
    }

    /// <summary>An image stretched or shrunk to new bounds (normalized to the unrotated page).</summary>
    public async Task<bool> ResizeEditItemAsync(ContentEditItem item, Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        var crop = await CropOfAsync(item.PageNumber);
        var from = MainViewModel.ToUserSpaceRect(item.Bounds, crop);
        var to = MainViewModel.ToUserSpaceRect(bounds, crop);
        var t = PdfMatrix.CreateTranslation(-from.X, -from.Y) * PdfMatrix.CreateScale(to.Width / from.Width, to.Height / from.Height) * PdfMatrix.CreateTranslation(to.X, to.Y);
        return await ApplyContentEditsAsync(new PdfContentEdit[] { new PdfTransformContent(item.PageNumber, Target(item), item.Id, t) },
            item.Kind == ContentEditKind.Text ? "Resized the paragraph." : "Resized the image.", item.Kind == ContentEditKind.Text ? "Resize Paragraph" : "Resize Image");
    }

    /// <summary>Turns an image a quarter turn about its centre (positive: clockwise as seen).</summary>
    public async Task<bool> RotateEditItemAsync(ContentEditItem item, int degreesClockwise)
    {
        var crop = await CropOfAsync(item.PageNumber);
        var box = MainViewModel.ToUserSpaceRect(item.Bounds, crop);
        double cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2;
        var t = PdfMatrix.CreateTranslation(-cx, -cy) * PdfMatrix.CreateRotation(-degreesClockwise * Math.PI / 180) * PdfMatrix.CreateTranslation(cx, cy);
        return await ApplyContentEditsAsync(new PdfContentEdit[] { new PdfTransformContent(item.PageNumber, Target(item), item.Id, t) }, "Turned the image.", "Turn Image");
    }

    public Task<bool> DeleteEditItemAsync(ContentEditItem item) =>
        ApplyContentEditsAsync(new PdfContentEdit[] { new PdfDeleteContent(item.PageNumber, Target(item), item.Id) },
            item.Kind == ContentEditKind.Text ? "Deleted the paragraph." : "Deleted the image.", item.Kind == ContentEditKind.Text ? "Delete Paragraph" : "Delete Image");

    [RelayCommand]
    public async Task DeleteSelectedContentAsync()
    {
        if (SelectedEditItem is { } item) await DeleteEditItemAsync(item);
    }

    /// <summary>Replaces an image with a picture from a file, fitted into its place.</summary>
    public async Task<bool> ReplaceImageAsync(ContentEditItem item, string? path = null)
    {
        if (item.Kind != ContentEditKind.Image) return false;
        path ??= PickImageFileFunc?.Invoke();
        if (path == null) return false;
        var image = LoadImage(path);
        if (image == null) return false;
        return await ApplyContentEditsAsync(new PdfContentEdit[] { new PdfReplaceImage(item.PageNumber, item.Id, image) }, "Replaced the image.", "Replace Image");
    }

    [RelayCommand]
    public async Task ReplaceSelectedImageAsync()
    {
        if (SelectedEditItem is { Kind: ContentEditKind.Image } item) await ReplaceImageAsync(item);
    }

    [RelayCommand]
    public async Task RotateSelectedImageClockwiseAsync()
    {
        if (SelectedEditItem is { Kind: ContentEditKind.Image } item) await RotateEditItemAsync(item, 90);
    }

    [RelayCommand]
    public async Task RotateSelectedImageCounterclockwiseAsync()
    {
        if (SelectedEditItem is { Kind: ContentEditKind.Image } item) await RotateEditItemAsync(item, -90);
    }

    /// <summary>New text whose first line starts (top-left, as seen) at a point normalized to the unrotated page.</summary>
    public async Task<bool> AddTextAtAsync(int pageNumber, Point at, string text)
    {
        IsAddingText = false;
        if (text.Trim().Length == 0) return false;
        var crop = await CropOfAsync(pageNumber);
        int rotation = pageNumber >= 1 && pageNumber <= Pages.Count ? Pages[pageNumber - 1].IntrinsicRotation : 0;
        // Upright as the page is displayed: the baseline runs along the page's rotation.
        double angle = rotation * Math.PI / 180, size = NewTextFormat.Size;
        double x = crop.X + at.X * crop.Width, y = crop.Y + (1 - at.Y) * crop.Height;
        var baseline = new PdfPoint(x + Math.Sin(angle) * 0.8 * size, y - Math.Cos(angle) * 0.8 * size);
        var format = NewTextFormat with { AngleDegrees = rotation };
        return await ApplyContentEditsAsync(new PdfContentEdit[] { new PdfAddText(pageNumber, baseline, text, format) }, "Added text.", "Add Text");
    }

    /// <summary>A picture from a file, placed in the middle of the page at up to half its width.</summary>
    [RelayCommand]
    public async Task AddImageAsync()
    {
        if (!IsEditingContent) IsEditingContent = true;
        if (!IsEditingContent) return;
        var path = PickImageFileFunc?.Invoke();
        if (path != null) await AddImageFromFileAsync(CurrentPageNumber, path);
    }

    public async Task<bool> AddImageFromFileAsync(int pageNumber, string path)
    {
        var image = LoadImage(path);
        if (image == null) return false;
        var crop = await CropOfAsync(pageNumber);
        int rotation = Pages[pageNumber - 1].IntrinsicRotation;
        // Upright as the page is displayed (turned with the page's rotation), half the page at most, never above 72 dpi.
        bool sideways = rotation is 90 or 270;
        double seenW = sideways ? crop.Height : crop.Width, seenH = sideways ? crop.Width : crop.Height;
        double scale = Math.Min(1.0, Math.Min(seenW * 0.5 / image.Width, seenH * 0.5 / image.Height));
        double w = image.Width * scale, h = image.Height * scale;
        var bounds = new PdfRect(crop.X + (crop.Width - w) / 2, crop.Y + (crop.Height - h) / 2, w, h);
        return await ApplyContentEditsAsync(new PdfContentEdit[] { new PdfAddImage(pageNumber, bounds, image, rotation) }, "Added the image.", "Add Image");
    }

    private PdfImageContent? LoadImage(string path)
    {
        try
        {
            return Services.EditImageLoader.Load(path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException
                                       or System.IO.FileFormatException or OverflowException)
        {
            ShowAlert($"The picture could not be read:\n\n{ex.Message}", "Image", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private static PdfEditTarget Target(ContentEditItem item) => item.Kind == ContentEditKind.Text ? PdfEditTarget.Text : PdfEditTarget.Image;

    internal static PdfRect ToUserSpaceRect(Rect normalized, PdfRect crop) =>
        new(crop.X + normalized.X * crop.Width, crop.Y + (1 - normalized.Y - normalized.Height) * crop.Height, normalized.Width * crop.Width, normalized.Height * crop.Height);

    /// <summary>
    /// Applies edits as a new revision in memory (written as an incremental update on Save), with
    /// the previous revision kept for Undo. Signed documents are warned about once: the edit
    /// is recorded after the signatures, which then show the document was changed.
    /// </summary>
    public async Task<bool> ApplyContentEditsAsync(IReadOnlyList<PdfContentEdit> edits, string description, string undoName = "Edit") =>
        await ApplyContentEditsCoreAsync(edits, description, undoName) == EditOutcome.Applied;

    private enum EditOutcome { Applied, NothingChanged, Refused }

    /// <summary>Signed documents are warned about once: the edit is recorded after the signatures, which then show the document was changed.</summary>
    private bool ConfirmSignedEdit()
    {
        if (!HasSignatures || _signedEditConfirmed) return true;
        if (!Confirm("This document is signed. Editing it adds a revision after the signatures, and they will show that the document was changed after signing.\n\nEdit it anyway?",
                "Edit a signed document"))
            return false;
        _signedEditConfirmed = true;
        return true;
    }

    private async Task<EditOutcome> ApplyContentEditsCoreAsync(IReadOnlyList<PdfContentEdit> edits, string description, string undoName)
    {
        if (WhyCannotEditContent() is { } reason)
        {
            StatusText = reason;
            return EditOutcome.Refused;
        }
        if (!ConfirmSignedEdit()) return EditOutcome.Refused;
        byte[] before = _docService.CurrentBytes!;
        PdfContentEditResult result;
        if (edits.Count == 0) return EditOutcome.NothingChanged;
        try
        {
            var fonts = EditFontCatalog ?? SystemFontCatalog.Installed;
            result = await WithEditDocumentAsync((doc, bytes) => PdfContentEditor.Apply(doc, bytes, edits, new PdfContentEditOptions { Fonts = fonts }));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or System.IO.IOException or PdfEngine.Exceptions.PdfException)
        {
            StatusText = "The edit could not be made.";
            ShowAlert($"The edit could not be made:\n\n{ex.Message}", "Edit Text & Images", MessageBoxButton.OK, MessageBoxImage.Warning);
            return EditOutcome.Refused;
        }
        if (ReferenceEquals(result.Bytes, before))
        {
            StatusText = result.Warnings.FirstOrDefault() ?? "Nothing changed.";
            return EditOutcome.NothingChanged;
        }

        await RecordRevisionAsync(undoName, before, result.Bytes, edits.Select(e => e.PageNumber).Distinct().ToList());
        string fontsNote = result.EmbeddedFonts.Count > 0 ? $" Embedded {string.Join(", ", result.EmbeddedFonts)} for characters the document's fonts lack." : string.Empty;
        StatusText = description + fontsNote + (result.Warnings.Count > 0 ? " " + string.Join(" ", result.Warnings) : string.Empty);
        return EditOutcome.Applied;
    }

    /// <summary>Loads a revision: the pages it changed are drawn again, and their text and edit items re-read.</summary>
    private async Task ShowRevisionAsync(byte[] bytes, IReadOnlyList<int>? pages)
    {
        await _docService.ReloadFromBytesAsync(bytes);
        await LoadFormAsync();
        var changed = pages ?? Enumerable.Range(1, Pages.Count).ToList();
        // A paragraph being edited on another revision: its id belongs to that one. (One begun on
        // this revision, after the commit that made it, goes on.)
        if (ActiveTextEdit is { } editing && !ReferenceEquals(editing.BeganOn, bytes)) CancelTextEdit();
        SelectedEditItem = null;
        var reread = new List<PageViewModel>();
        foreach (int number in changed.Where(n => n >= 1 && n <= Pages.Count))
        {
            var page = Pages[number - 1];
            page.UnloadImage();
            if (number - 1 < Thumbnails.Count) Thumbnails[number - 1].UnloadThumbnail();
            page.TextSegments.Clear();
            page.IsTextExtracted = false;
            if (page.EditItemsLoaded) reread.Add(page);
            page.EditItems.Clear();
            page.EditItemsLoaded = false;
        }
        _cache.Clear();
        _formChangedSinceSave = true; // an in-memory revision, written as it is on Save
        HasUnsavedChanges = true;
        _ = RenderVisiblePagesAsync();
        _ = RenderThumbnailsAsync();
        // The pages being shown for editing are read again (their ids belong to the old revision).
        foreach (var page in reread) await EnsureEditItemsAsync(page);
        if (HasSignatures) _ = ValidateSignaturesAsync();
    }
}
