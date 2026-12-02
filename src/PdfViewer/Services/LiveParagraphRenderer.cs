using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using PdfEngine.Exceptions;
using PdfEngine.Geometry;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Editing;

namespace PdfViewer.Services;

/// <summary>What to draw while a paragraph is edited: the edit, and the part of its page (normalized to the unrotated page, top-left origin) at a scale.</summary>
public sealed record LiveRenderRequest(PdfReplaceText Edit, PdfRect CropBox, int IntrinsicRotation, Rect Region, double PixelsPerPoint, bool NightMode);

/// <summary>A drawn part of a page: <paramref name="Bounds"/> normalized to the unrotated page.</summary>
public sealed record LiveRender(BitmapSource Image, Rect Bounds);

/// <summary>
/// Draws a paragraph as it is being edited, in its real fonts: after a short pause in typing, the edit
/// is made on a copy of the document (no revision is recorded), and only the paragraph's part of the
/// page is drawn from it, through the same vector path as the page. A new request cancels the one
/// before; the copy is closed as soon as it is drawn.
/// </summary>
public sealed class LiveParagraphRenderer : IDisposable
{
    private readonly Func<PdfReplaceText, Task<byte[]>> _apply;
    private readonly IPdfDocumentService _service;
    private readonly string? _password;
    private readonly TimeSpan _pause;
    private CancellationTokenSource? _current;
    private bool _disposed;

    /// <param name="apply">Makes the edit on the shown revision and returns the new file (without recording it).</param>
    /// <param name="pause">How long typing must pause before a drawing starts.</param>
    public LiveParagraphRenderer(Func<PdfReplaceText, Task<byte[]>> apply, IPdfDocumentService service, string? password, TimeSpan? pause = null)
    {
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _password = password;
        _pause = pause ?? TimeSpan.FromMilliseconds(150);
    }

    /// <summary>The part of the page with the edit made, or null when a newer request came, the edit failed, or the vector path is not available.</summary>
    public async Task<LiveRender?> RenderAsync(LiveRenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed) return null;
        var cts = new CancellationTokenSource();
        Cancel(Interlocked.Exchange(ref _current, cts));
        var ct = cts.Token;
        try
        {
            await Task.Delay(_pause, ct);
            byte[] bytes = await _apply(request.Edit);
            ct.ThrowIfCancellationRequested();
            using var document = await PdfVectorDocument.OpenAsync(bytes, password: _password, cancellationToken: ct);

            // The region in device pixels of the unrotated page: the page is drawn turned back by its /Rotate.
            var crop = request.CropBox;
            double scale = request.PixelsPerPoint, pageW = crop.Width * scale, pageH = crop.Height * scale;
            var r = Rect.Intersect(request.Region, new Rect(0, 0, 1, 1));
            if (r.IsEmpty) return null;
            int x0 = (int)Math.Floor(r.X * pageW), y0 = (int)Math.Floor(r.Y * pageH);
            int x1 = (int)Math.Ceiling(r.Right * pageW), y1 = (int)Math.Ceiling(r.Bottom * pageH);
            var image = await _service.RenderDocumentRegionAsync(document, request.Edit.PageNumber, -request.IntrinsicRotation, scale,
                x0, y0, x1 - x0, y1 - y0, request.NightMode, ct);
            ct.ThrowIfCancellationRequested();
            return image == null ? null : new LiveRender(image, new Rect(x0 / pageW, y0 / pageH, (x1 - x0) / pageW, (y1 - y0) / pageH));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or System.IO.IOException
                                       or PdfException)
        {
            return null; // the drawing made from the layout stays
        }
        finally
        {
            Interlocked.CompareExchange(ref _current, null, cts);
            cts.Dispose();
        }
    }

    /// <summary>Stops the drawing under way, if any.</summary>
    public void Cancel() => Cancel(Interlocked.Exchange(ref _current, null));

    private static void Cancel(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished meanwhile.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}
