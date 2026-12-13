using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Embed;

namespace PdfViewer.Web.Interop;

/// <summary>
/// The render-only side of the opt-in render worker (wwwroot/js/render-worker.js): a second .NET
/// runtime, started from this app's own _framework inside a dedicated Web Worker, opens a copy of
/// the document and draws pages, so that the page's own thread stays free for input. Program.Main
/// never runs there; render-worker.js calls these methods through [JSExport]. The pixels go back
/// through <see cref="Deliver"/>, as a view of WebAssembly memory that the script copies once.
/// </summary>
[SupportedOSPlatform("browser")]
internal static partial class RenderWorkerExports
{
    public const string ModuleName = "render-worker";

    private static ViewerDocument? _doc;
    private static OnDemandFontSource? _fonts;

    /// <summary>Opens a copy of the document; returns its page count. A document open before is closed.</summary>
    [JSExport]
    public static async Task<int> Open(byte[] bytes, string? password)
    {
        if (_doc is { } old)
        {
            _doc = null;
            await old.DisposeAsync();
        }
        _fonts ??= OnDemandFontSource.Bundled((file, _) => FetchFontAsync(file, false), (file, _) => FetchFontAsync(file, true));
        _doc = await ViewerDocument.OpenAsync(bytes, string.IsNullOrEmpty(password) ? null : password, new ViewerOptions
        {
            MaxFileBytes = 512L * 1024 * 1024,
            ImageCacheBytes = 64L * 1024 * 1024,
            MaxBitmapPixels = 4096L * 4096,
            Fonts = _fonts,
        });
        return _doc.PageCount;
    }

    /// <summary>Draws a page and hands its pixels to the script (<see cref="Deliver"/>) under <paramref name="id"/>.</summary>
    [JSExport]
    public static async Task Render(int id, int page, double scale, bool night)
    {
        var doc = _doc ?? throw new InvalidOperationException("No document is open in the render worker.");
        var bitmap = await doc.RenderPageAsync(page, scale, night);
        Deliver(id, bitmap.Pixels, bitmap.Width, bitmap.Height, bitmap.Scale,
            bitmap.BuildTime.TotalMilliseconds, bitmap.RasterTime.TotalMilliseconds, bitmap.TextRegionsWithoutFont, bitmap.ImagesNotDecoded);
    }

    /// <summary>Closes the document.</summary>
    [JSExport]
    public static async Task Close()
    {
        if (_doc is { } old)
        {
            _doc = null;
            await old.DisposeAsync();
        }
    }

    // The headless engine (pdfviewer-engine.mjs): documents that a host page opens in this worker,
    // several at a time, each under a handle. The viewer's own Open/Render/Close above are separate.
    private static readonly Dictionary<int, ViewerDocument> _docs = new();
    private static int _nextHandle;

    private static ViewerDocument DocumentOf(int handle) =>
        _docs.TryGetValue(handle, out var doc) ? doc : throw new InvalidOperationException("The document is closed.");

    /// <summary>Opens a document for the headless engine; returns its handle.</summary>
    [JSExport]
    public static async Task<int> OpenDocument(byte[] bytes, string? password)
    {
        _fonts ??= OnDemandFontSource.Bundled((file, _) => FetchFontAsync(file, false), (file, _) => FetchFontAsync(file, true));
        ViewerDocument doc;
        try
        {
            doc = await ViewerDocument.OpenAsync(bytes, string.IsNullOrEmpty(password) ? null : password, new ViewerOptions
            {
                MaxFileBytes = 512L * 1024 * 1024,
                ImageCacheBytes = 64L * 1024 * 1024,
                MaxBitmapPixels = 4096L * 4096,
                Fonts = _fonts,
            });
        }
        catch (ViewerOpenException ex)
        {
            // "Reason|message": the script turns the reason into the SDK's error code. The message never holds document content.
            throw new InvalidOperationException(ex.Failure + "|" + ex.Message, ex);
        }
        return Add(doc);
    }

    /**
     * A call on a headless document whose failure the script turns into an error code: a range that
     * could not be read, or the rest of a ranged file that could not be read or parsed, as
     * "Reason|message" (as OpenDocument does). Other failures pass unchanged.
     */
    private static async Task<T> Coded<T>(Task<T> call)
    {
        try
        {
            return await call;
        }
        catch (ViewerOpenException ex)
        {
            throw new InvalidOperationException(ex.Failure + "|" + ex.Message, ex);
        }
        catch (Exception ex) when (IsRangeFailure(ex))
        {
            throw new InvalidOperationException(ViewerOpenFailure.NetworkError + "|The file could not be read: the network failed or the server refused a range request.", ex);
        }
    }

    private static bool IsRangeFailure(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is ViewerRangeReadException) return true;
        return ex is AggregateException a && a.InnerExceptions.Any(IsRangeFailure);
    }

    private static int Add(ViewerDocument doc)
    {
        int handle = ++_nextHandle;
        _docs[handle] = doc;
        // A document read by ranges lays out pages not read yet at the first page's size: the
        // script hears of each change with the next answer (TakePageInfo).
        doc.PagesChanged += () => _pagesChanged.Add(handle);
        return handle;
    }

    // Documents read by ranges: the range reader of each, under the file number the script gave
    // it (the script fetches the ranges from the URL it opened, and answers through ReceiveRange).
    private static readonly Dictionary<int, EmbedRangeReader> _readers = new();
    private static readonly Dictionary<int, int> _fileOf = new();   // handle -> file
    private static readonly HashSet<int> _pagesChanged = new();

    /// <summary>
    /// Opens a document for the headless engine by ranges, without reading the whole file first:
    /// each range the engine needs goes to the script as a fetchRange message under
    /// <paramref name="file"/> (a number the script chose, not in use), and comes back through
    /// <see cref="ReceiveRange"/>. Returns the document's handle.
    /// </summary>
    [JSExport]
    public static async Task<int> OpenDocumentRanged(int file, double length, string? password)
    {
        if (file < 1 || _readers.ContainsKey(file)) throw new InvalidOperationException("The file number is in use.");
        if (length < 1 || length > MaxFileBytes || length != Math.Floor(length)) throw new InvalidOperationException("TooLarge|The file is larger than 512 MB.");
        _fonts ??= OnDemandFontSource.Bundled((f, _) => FetchFontAsync(f, false), (f, _) => FetchFontAsync(f, true));
        var reader = new EmbedRangeReader(file, (long)length, PostRange);
        _readers[file] = reader;
        ViewerDocument doc;
        try
        {
            doc = await ViewerDocument.OpenRangedAsync(reader, string.IsNullOrEmpty(password) ? null : password, new ViewerOptions
            {
                MaxFileBytes = MaxFileBytes,
                ImageCacheBytes = 64L * 1024 * 1024,
                MaxBitmapPixels = 4096L * 4096,
                Fonts = _fonts,
            }, new PdfEngine.Vector.Parsing.PdfRangedOptions
            {
                MaxConcurrentRequests = EmbedProtocol.MaxRangeRequestsInFlight,
                MaxRequestBytes = EmbedProtocol.MaxRangeBytes,
            });
        }
        catch (ViewerOpenException ex)
        {
            reader.Close();
            _readers.Remove(file);
            throw new InvalidOperationException(ex.Failure + "|" + ex.Message, ex);
        }
        catch
        {
            reader.Close();
            _readers.Remove(file);
            throw;
        }
        int handle = Add(doc);
        _fileOf[handle] = file;
        return handle;
    }

    /// <summary>
    /// The script's answer to a fetchRange request: the bytes, or why it failed. False when no
    /// request of that file and number is waiting (the document was closed, or the request timed out).
    /// </summary>
    [JSExport]
    public static bool ReceiveRange(int file, int requestId, bool ok, string? errorCode, string? errorMessage, byte[]? data)
    {
        if (!_readers.TryGetValue(file, out var reader)) return false;
        return reader.Receive(new EmbedRangeReply(requestId, file, ok, errorCode, errorMessage), ok ? data ?? [] : []);
    }

    /// <summary>
    /// Like <see cref="PageInfo"/>, but only when a page's size changed since the last call (a
    /// document read by ranges); otherwise empty.
    /// </summary>
    [JSExport]
    public static double[] TakePageInfo(int handle) =>
        _pagesChanged.Remove(handle) && _docs.ContainsKey(handle) ? PageInfo(handle) : [];

    private const long MaxFileBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Each page's size as shown, in points (its /Rotate applied), and its /Rotate in degrees:
    /// width, height and rotation for page 1, then for page 2, and so on.
    /// </summary>
    [JSExport]
    public static double[] PageInfo(int handle)
    {
        var doc = DocumentOf(handle);
        var info = new double[doc.PageCount * 3];
        for (int i = 0; i < doc.PageCount; i++)
        {
            info[3 * i] = doc.Pages[i].Width;
            info[3 * i + 1] = doc.Pages[i].Height;
            info[3 * i + 2] = i < doc.Geometry.Count ? doc.Geometry[i].Rotation : 0;
        }
        return info;
    }

    /// <summary>Draws page <paramref name="page"/> (1-based) of a headless document; the pixels go to the script under <paramref name="id"/>.</summary>
    [JSExport]
    public static async Task RenderDocument(int handle, int id, int page, double scale)
    {
        var bitmap = await Coded(DocumentOf(handle).RenderPageAsync(page, scale));
        Deliver(id, bitmap.Pixels, bitmap.Width, bitmap.Height, bitmap.Scale,
            bitmap.BuildTime.TotalMilliseconds, bitmap.RasterTime.TotalMilliseconds, bitmap.TextRegionsWithoutFont, bitmap.ImagesNotDecoded);
    }

    /// <summary>The plain text of page <paramref name="page"/> (1-based), in reading order.</summary>
    [JSExport]
    public static Task<string> PageText(int handle, int page) => Coded(DocumentOf(handle).GetPageTextAsync(page));

    /// <summary>
    /// The lines of text of page <paramref name="page"/> (1-based) with their places, as JSON:
    /// [{ text, x, y, width, height, angle }], the box in points from the top-left of the page as
    /// shown (the box around the line's characters), angle the direction of the text in degrees
    /// (0 left to right, 90 top to bottom).
    /// </summary>
    [JSExport]
    public static async Task<string> PageTextItems(int handle, int page)
    {
        var layout = await Coded(DocumentOf(handle).GetTextLayoutAsync(page));
        var json = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(json))
        {
            w.WriteStartArray();
            var text = new System.Text.StringBuilder();
            foreach (var line in layout.Lines)
            {
                text.Clear();
                double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
                for (int i = line.Start; i < line.End; i++)
                {
                    var g = layout.Glyphs[i];
                    text.Append(g.Text);
                    if (g.Box is { Width: <= 0, Height: <= 0 }) continue;
                    left = Math.Min(left, g.Box.X);
                    top = Math.Min(top, g.Box.Y);
                    right = Math.Max(right, g.Box.X + g.Box.Width);
                    bottom = Math.Max(bottom, g.Box.Y + g.Box.Height);
                }
                if (text.Length == 0 || left > right) continue;
                w.WriteStartObject();
                w.WriteString("text", text.ToString());
                w.WriteNumber("x", Math.Round(left, 2));
                w.WriteNumber("y", Math.Round(top, 2));
                w.WriteNumber("width", Math.Round(right - left, 2));
                w.WriteNumber("height", Math.Round(bottom - top, 2));
                double angle = Math.Atan2(line.Uy, line.Ux) * 180 / Math.PI;
                w.WriteNumber("angle", Math.Round(angle < 0 ? angle + 360 : angle, 1) % 360);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(json.WrittenSpan);
    }

    /// <summary>
    /// The matches of <paramref name="query"/> on page <paramref name="page"/> (1-based), with the
    /// viewer's search rules, as JSON: [{ rects: [[x, y, width, height], …], before, match, after }].
    /// </summary>
    [JSExport]
    public static async Task<string> SearchPage(int handle, int page, string query, bool matchCase, bool wholeWord)
    {
        var hits = await Coded(DocumentOf(handle).SearchPageAsync(page, query, matchCase, wholeWord));
        var json = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(json))
        {
            w.WriteStartArray();
            foreach (var hit in hits)
            {
                w.WriteStartObject();
                w.WriteStartArray("rects");
                foreach (var r in hit.Rects)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(Math.Round(r.X, 2));
                    w.WriteNumberValue(Math.Round(r.Y, 2));
                    w.WriteNumberValue(Math.Round(r.Width, 2));
                    w.WriteNumberValue(Math.Round(r.Height, 2));
                    w.WriteEndArray();
                }
                w.WriteEndArray();
                w.WriteString("before", hit.Before);
                w.WriteString("match", hit.Match);
                w.WriteString("after", hit.After);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(json.WrittenSpan);
    }

    /// <summary>Closes a headless document and frees its memory; a handle that is already closed is ignored.</summary>
    [JSExport]
    public static async Task CloseDocument(int handle)
    {
        _pagesChanged.Remove(handle);
        if (_fileOf.Remove(handle, out int file) && _readers.Remove(file, out var reader)) reader.Close();
        if (_docs.Remove(handle, out var doc)) await doc.DisposeAsync();
    }

    /// <summary>A bundled font file from this origin; with <paramref name="reload"/>, past the HTTP cache.</summary>
    private static async Task<byte[]?> FetchFontAsync(string file, bool reload)
    {
        int length = await FetchFont(file, reload);
        if (length < 0) return null;
        var bytes = new byte[length];
        TakeFont(file, bytes);
        return bytes;
    }

    [JSImport("deliver", ModuleName)]
    private static partial void Deliver(int id, [JSMarshalAs<JSType.MemoryView>] ArraySegment<byte> bgra, int width, int height, double scale,
        double interpretMs, double drawMs, int textWithoutFont, int imagesNotDecoded);

    /// <summary>Fetches a bundled font file (same origin); its length, or -1. <see cref="TakeFont"/> copies it out.</summary>
    [JSImport("fetchFont", ModuleName)]
    [return: JSMarshalAs<JSType.Promise<JSType.Number>>]
    private static partial Task<int> FetchFont(string file, bool reload);

    /// <summary>A fetchRange request (JSON, <see cref="EmbedProtocol.FetchRange"/>) to the script.</summary>
    [JSImport("postRange", ModuleName)]
    private static partial void PostRange(string json);

    [JSImport("takeFont", ModuleName)]
    private static partial void TakeFont(string file, [JSMarshalAs<JSType.MemoryView>] Span<byte> into);
}
