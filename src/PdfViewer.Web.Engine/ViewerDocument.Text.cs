using PdfEngine.Documents;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Text;

namespace PdfViewer.Web.Engine;

/// <summary>What a text edit did: whether the document changed, and what the engine warned about (characters no font has).</summary>
public readonly record struct ViewerTextEditResult(bool Written, IReadOnlyList<string> Warnings);

/// <summary>
/// Editing the text of the pages, as the desktop app's Edit Text does: paragraphs read, laid out
/// and replaced by the engine's <see cref="PdfContentEditor"/>. Text edits are made on their own base
/// (the file as opened with the reader's text edits), each an incremental update with an undo
/// step of its own; the reader's annotations and form values are written over that base again,
/// so the current revision (<see cref="Bytes"/>) always has both.
/// </summary>
public sealed partial class ViewerDocument
{
    // The file with the reader's text edits (null: none), and the bases before (undo) and after (redo) them.
    private (PdfVectorDocument Document, byte[] Bytes)? _textBase;
    // Each step keeps a whole file, so the history is bounded: the oldest steps go first.
    private readonly List<byte[]?> _textUndo = new();
    private readonly List<byte[]?> _textRedo = new();

    /// <summary>Most text edits that can be undone (or redone).</summary>
    public const int MaxTextUndoSteps = 50;

    /// <summary>Most bytes the undo (and the redo) history of text edits keeps; older steps are dropped.</summary>
    public const long MaxTextUndoBytes = 256L * 1024 * 1024;
    // The annotations and form values written last, written again over a new text base.
    private (IReadOnlyList<Annotations.ViewerAnnotation> FromFile, IReadOnlyList<Annotations.ViewerAnnotation> Annotations,
        IReadOnlyList<(string Name, IReadOnlyList<string> Values)> Values)? _lastEdits;

    /// <summary>
    /// Fonts for characters the document's fonts lack, and for bold, italic and other families a text
    /// edit asks for (a browser has none installed: the host gives the bundled ones). Null: the
    /// platform's installed fonts.
    /// </summary>
    public SystemFontCatalog? EditFonts { get; set; }

    private PdfContentEditOptions EditOptions => new() { Fonts = EditFonts ?? SystemFontCatalog.Installed };

    /// <summary>
    /// The document lets the reader change its text: complete, its permissions allow changes (ISO
    /// 32000-2 Table 22, bit 4) and its signatures allow edits (a certified document does not).
    /// </summary>
    public bool CanEditText => IsComplete && SignaturesAllowEdits && _signed.CertificationLevel is null
                               && (_document.Security is not { } s || PdfDocumentPermissions.FromFlags(s.Permissions, s.Revision, s.IsOwner).CanModify);

    /// <summary>Why the text cannot be edited, or null when it can.</summary>
    public string? TextEditRestriction =>
        CanEditText ? null
        : !IsComplete ? "The file is still loading."
        : EditRestriction ?? (_signed.CertificationLevel != null ? "This document is certified: its text cannot be changed."
            : "This document's security settings do not allow changing its text.");

    /// <summary>Counts changes of the text base (an edit, an undo, a redo): paragraph ids belong to one of them.</summary>
    public int TextRevision { get; private set; }

    public bool CanUndoTextEdit => _textUndo.Count > 0;
    public bool CanRedoTextEdit => _textRedo.Count > 0;

    /// <summary>A page's paragraphs (with the ids the other text calls take), from the current text base.</summary>
    public Task<PdfEditablePage> ReadParagraphsAsync(int page, CancellationToken cancellationToken = default) =>
        WithTextBaseAsync(page, (doc, _) => PdfContentEditor.Read(doc, page, EditOptions.Fonts), cancellationToken);

    /// <summary>A paragraph edit laid out as it would be written (nothing is written).</summary>
    public Task<PdfTextPreview> PreviewTextAsync(PdfReplaceText edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return WithTextBaseAsync(edit.PageNumber, (doc, _) => PdfContentEditor.Preview(doc, edit, EditOptions), cancellationToken);
    }

    /// <summary>
    /// The pixels <paramref name="region"/> of the page at <paramref name="scale"/> with
    /// <paramref name="edit"/> made, for showing an edit while it is typed: the edit is made on a copy
    /// that is drawn and dropped (nothing is recorded). The reader's annotations are not on it.
    /// </summary>
    public async Task<ViewerBitmap> RenderTextEditAsync(PdfReplaceText edit, double scale, PageTile region, bool night = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!(scale > 0) || double.IsInfinity(scale)) throw new ArgumentOutOfRangeException(nameof(scale));
        if (region.Width <= 0 || region.Height <= 0 || (long)region.Width * region.Height > _options.MaxBitmapPixels)
            throw new ArgumentOutOfRangeException(nameof(region));
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (baseDoc, baseBytes) = await EditBaseAsync(cancellationToken).ConfigureAwait(false);
            var result = PdfContentEditor.Apply(baseDoc, baseBytes, [edit], EditOptions);
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(result.Bytes, baseBytes))
                return await RenderRegionCoreAsync(baseDoc, edit.PageNumber, scale, region, night, cancellationToken).ConfigureAwait(false);
            using var edited = await OpenRevisionAsync(result.Bytes, cancellationToken).ConfigureAwait(false);
            try
            {
                return await RenderRegionCoreAsync(edited, edit.PageNumber, scale, region, night, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                PdfTextExtractor.Invalidate(edited);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Makes a paragraph edit: a new text base (an incremental update, one undo step), with the
    /// reader's annotations and form values written over it again. Not written when it changes nothing.
    /// </summary>
    public async Task<ViewerTextEditResult> ApplyTextEditAsync(PdfReplaceText edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!CanEditText) throw new InvalidOperationException(TextEditRestriction);
            var (baseDoc, baseBytes) = await EditBaseAsync(cancellationToken).ConfigureAwait(false);
            var result = PdfContentEditor.Apply(baseDoc, baseBytes, [edit], EditOptions);
            if (ReferenceEquals(result.Bytes, baseBytes)) return new ViewerTextEditResult(false, result.Warnings);
            var doc = await OpenRevisionAsync(result.Bytes, cancellationToken).ConfigureAwait(false);
            var previous = _textBase?.Bytes;
            // The history changes only once the new revision is made (UseTextBaseAsync rolls back when it fails).
            await UseTextBaseAsync(doc, result.Bytes, cancellationToken).ConfigureAwait(false);
            Push(_textUndo, previous);
            _textRedo.Clear();
            return new ViewerTextEditResult(true, result.Warnings);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Takes the last text edit back (the annotations stay). False when there is none.</summary>
    public Task<bool> UndoTextEditAsync(CancellationToken cancellationToken = default) => StepTextEditAsync(_textUndo, _textRedo, cancellationToken);

    /// <summary>Makes the text edit taken back again. False when there is none.</summary>
    public Task<bool> RedoTextEditAsync(CancellationToken cancellationToken = default) => StepTextEditAsync(_textRedo, _textUndo, cancellationToken);

    private async Task<bool> StepTextEditAsync(List<byte[]?> from, List<byte[]?> to, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (from.Count == 0) return false;
            var bytes = from[^1];
            var doc = bytes == null ? null : await OpenRevisionAsync(bytes, cancellationToken).ConfigureAwait(false);
            var current = _textBase?.Bytes;
            await UseTextBaseAsync(doc, bytes, cancellationToken).ConfigureAwait(false);
            from.RemoveAt(from.Count - 1);
            Push(to, current);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A step onto a history, the oldest steps dropped past its bounds (a null step, the file as opened, costs nothing).</summary>
    private static void Push(List<byte[]?> history, byte[]? bytes)
    {
        history.Add(bytes);
        while (history.Count > MaxTextUndoSteps || (history.Count > 1 && history.Sum(b => (long)(b?.Length ?? 0)) > MaxTextUndoBytes))
            history.RemoveAt(0);
    }

    /// <summary>
    /// A new text base (null: none, the file as opened), and the current revision made again over it.
    /// All or nothing: when the revision cannot be made, the base, the revision and the document stay
    /// as they were (and <paramref name="doc"/> is closed). Called holding the gate.
    /// </summary>
    private async Task UseTextBaseAsync(PdfVectorDocument? doc, byte[]? bytes, CancellationToken cancellationToken)
    {
        var oldBase = _textBase;
        var old = oldBase?.Document;
        var before = _document;
        _textBase = doc == null ? null : (doc, bytes!);
        try
        {
            if (_lastEdits is { } edits)
            {
                await ComposeAsync(edits.FromFile, edits.Annotations, edits.Values, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var (baseDoc, baseBytes) = await EditBaseAsync(cancellationToken).ConfigureAwait(false);
                _document = baseDoc;
                _bytes = baseBytes;
                Retire(before);
            }
        }
        catch
        {
            // ComposeAsync changes the document only at its end: it is as it was.
            _textBase = oldBase;
            if (doc != null && !ReferenceEquals(doc, _document))
            {
                PdfTextExtractor.Invalidate(doc);
                doc.Dispose();
            }
            throw;
        }
        TextRevision++;
        // The old base was the current revision too when there were no annotations: closed with it then.
        if (!ReferenceEquals(old, before)) Retire(old);
    }

    /// <summary>Runs <paramref name="work"/> on the text base (the file with the reader's text edits), holding the gate.</summary>
    private async Task<T> WithTextBaseAsync<T>(int page, Func<PdfVectorDocument, byte[], T> work, CancellationToken cancellationToken)
    {
        if (page < 1 || page > PageCount) throw new ArgumentOutOfRangeException(nameof(page));
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (doc, bytes) = await EditBaseAsync(cancellationToken).ConfigureAwait(false);
            return work(doc, bytes);
        }
        finally
        {
            _gate.Release();
        }
    }
}
