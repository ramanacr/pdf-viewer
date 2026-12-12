using PdfEngine.Vector.Services;

namespace PdfViewer.Web.Engine;

/// <summary>
/// A file embedded in the document: in its /EmbeddedFiles name tree, or on a page in a file
/// attachment annotation (<see cref="PageNumber"/>, 0 for the name tree). <see cref="Name"/> and
/// <see cref="Description"/> are the document's text, untrusted. <see cref="Size"/> is -1 when the
/// data cannot be decoded.
/// </summary>
public sealed record ViewerAttachment(int Index, string Name, string? Description, string? MimeType, DateTime? Created, DateTime? Modified, long Size, int PageNumber);

public sealed partial class ViewerDocument
{
    /// <summary>The document's embedded files: the name tree's first, then the pages' file attachment annotations.</summary>
    public async Task<IReadOnlyList<ViewerAttachment>> GetAttachmentsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return PdfAttachments.List(_document)
                .Select(a => new ViewerAttachment(a.Index, a.Name, a.Description, a.MimeType, null, a.Modified, a.Size,
                    a.Source == PdfAttachmentSource.Annotation ? a.PageNumber : 0))
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The decoded bytes of attachment <paramref name="index"/> (see <see cref="GetAttachmentsAsync"/>).</summary>
    public async Task<byte[]> ReadAttachmentAsync(int index, CancellationToken cancellationToken = default)
    {
        await EnsureCompleteAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return PdfAttachments.Extract(_document, index);
        }
        finally
        {
            _gate.Release();
        }
    }
}
