using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using PdfEngine.Vector.Skia;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Demo;
using PdfViewer.Web.Engine.Embed;
using PdfViewer.Web.Interop;
using PdfEngine.Vector.Fonts;

namespace PdfViewer.Web.Components;

/// <summary>
/// The viewer page: toolbar, side panel (outline, search results), the pages and the status bar.
/// Pages are laid out at their full size and drawn only when near the view, most central first,
/// one at a time; rendered bitmaps are kept in a bounded cache and canvases far from the view are
/// emptied. All engine work goes through <see cref="ViewerDocument"/>. The same component is the
/// embedded viewer of the embed SDK (Viewer.Embed.cs); selection, thumbnails, download and print
/// are in the other partial files.
/// </summary>
[SupportedOSPlatform("browser")]
public sealed partial class Viewer : IAsyncDisposable
{
    private enum ZoomMode { FitWidth, FitPage, Custom }
    private enum Panel { Outline, Thumbnails, Results, Comments }
    private enum Dialog { None, Help, Password, Link, CustomStamp }

    private static readonly double[] ZoomPresets = [0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4];
    private const double MinZoom = 0.1, MaxZoom = 8;

    /// <summary>CSS pixels per PDF point at 100 % (CSS has 96 pixels per inch, PDF 72 points).</summary>
    private const double CssPerPoint = 96.0 / 72.0;

    /// <summary>Canvases more than this many pages from the current one are emptied.</summary>
    private const int KeepDrawnPages = 4;

    /// <summary>
    /// Session limits; the font source is the device's fonts once the user lent them, else the
    /// bundled Liberation and Noto fonts, fetched as pages need them (a browser has no installed fonts).
    /// </summary>
    private ViewerOptions Options => new()
    {
        MaxFileBytes = 512L * 1024 * 1024,
        ImageCacheBytes = 64L * 1024 * 1024,
        MaxBitmapPixels = 4096L * 4096,
        Fonts = _lentFonts ?? _bundledFonts,
    };

    /// <summary>Families the font substitutes are chosen from (the Skia backend's chain), read from the device on request.</summary>
    private static readonly string[] LocalFontFamilies =
    [
        "Arial", "Times New Roman", "Courier New", "Symbol", "Segoe UI", "Arial Narrow", "Calibri", "Cambria", "Georgia", "Verdana",
        "Tahoma", "Trebuchet MS", "Consolas", "Palatino Linotype", "Book Antiqua", "Garamond", "Century Gothic", "Wingdings",
        "Segoe UI Symbol", "Cambria Math", "Monotype Corsiva", "Segoe Script", "Helvetica", "Helvetica Neue", "Times", "Courier",
        "Liberation Sans", "Liberation Serif", "Liberation Mono", "DejaVu Sans", "DejaVu Serif", "DejaVu Sans Mono", "Noto Sans",
        "Noto Serif", "Nirmala UI", "Ebrima", "Malgun Gothic", "Yu Gothic", "Microsoft YaHei",
    ];
    private const string LocalFontDirectory = "/local-fonts";

    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;

    private DotNetObjectReference<Viewer>? _self;
    private IJSObjectReference? _module;

    // Document.
    private ViewerDocument? _doc;
    private string _fileName = "";
    private IReadOnlyList<ViewerOutlineItem> _outline = [];
    private int _currentPage = 1;
    private readonly HashSet<int> _visible = new();

    // View.
    private ZoomMode _zoomMode = ZoomMode.FitWidth;
    private double _zoom = 1;
    private bool _night;
    private string _theme = "system";
    private bool _sidebarOpen = true;
    private Panel _panel = Panel.Outline;
    private Dialog _dialog;
    private bool _layoutChanged, _refit;
    private bool _twoColumns;
    private bool _scrollToStart;
    private double? _rescale;

    // Messages.
    private string? _error, _notice;
    private bool _noticeIsFonts, _noticeDismissed;
    private bool _loading;
    private string _loadingText = "";
    private string _status = "Loading…", _perf = "", _engineInfo = "";

    // Password prompt (for engines and platforms that can decrypt).
    private byte[]? _pendingBytes;
    private string _pendingName = "", _passwordPrompt = "", _password = "";

    // Search.
    private string _query = "", _searchedFor = "";
    private bool _matchCase, _searching;
    private int _searchPagesDone, _currentHit = -1;
    private readonly List<ViewerSearchHit> _hits = new();
    private readonly Dictionary<int, List<(ViewerSearchHit Hit, int Index)>> _hitsByPage = new();
    private CancellationTokenSource? _searchCts;

    // Rendering.
    private readonly PageBitmapCache _cache = new(160L * 1024 * 1024);
    private readonly Dictionary<int, (double Scale, bool Night)> _drawn = new();
    private readonly HashSet<(int Page, double Scale, bool Night)> _failed = new();
    private bool _pumping;
    private long _lastViewportTicks;

    /// <summary>How long the view must rest before a page that is not cached starts to be drawn.</summary>
    private const int ScrollIdleMs = 120;
    private readonly List<double> _renderTimes = new();

    // Device fonts (Local Font Access API, Chromium browsers).
    private bool _canUseLocalFonts, _localFontsLoaded;
    private int _localFontCount;
    private SkiaFontSource? _lentFonts;

    // Bundled fonts (wwwroot/fonts, and fonts/noto added at publish): fetched the first time a page
    // needs a face, kept for the session.
    private readonly OnDemandFontSource _bundledFonts;

    public Viewer()
    {
        _bundledFonts = OnDemandFontSource.Bundled((file, ct) => FetchBundledFontAsync(file, false, ct), (file, ct) => FetchBundledFontAsync(file, true, ct));
    }

    /// <summary>A bundled font file from this origin; with <paramref name="reload"/>, past the HTTP cache.</summary>
    private async Task<byte[]?> FetchBundledFontAsync(string file, bool reload, CancellationToken cancellationToken) =>
        _module == null ? null : await _module.InvokeAsync<byte[]?>("fetchFont", cancellationToken, file, _frame?.FontBase, reload);

    /// <summary>
    /// The bundled font families and their licence files (SIL Open Font License 1.1), for the About
    /// dialog. The Noto licences are written next to the fonts by eng/webdemo/noto_fonts.py as
    /// OFL-&lt;id&gt;.txt, by the ids of eng/webdemo/noto-fonts.json.
    /// </summary>
    private static readonly (string Family, string Licence)[] FontNotices =
    [
        ("Liberation Sans, Serif and Mono 2.1.5", "fonts/OFL.txt"),
        ("Noto Sans Arabic", "fonts/noto/OFL-arabic.txt"),
        ("Noto Sans Hebrew", "fonts/noto/OFL-hebrew.txt"),
        ("Noto Sans Devanagari", "fonts/noto/OFL-devanagari.txt"),
        ("Noto Sans Bengali", "fonts/noto/OFL-bengali.txt"),
        ("Noto Sans Gurmukhi", "fonts/noto/OFL-gurmukhi.txt"),
        ("Noto Sans Gujarati", "fonts/noto/OFL-gujarati.txt"),
        ("Noto Sans Oriya", "fonts/noto/OFL-oriya.txt"),
        ("Noto Sans Tamil", "fonts/noto/OFL-tamil.txt"),
        ("Noto Sans Telugu", "fonts/noto/OFL-telugu.txt"),
        ("Noto Sans Kannada", "fonts/noto/OFL-kannada.txt"),
        ("Noto Sans Malayalam", "fonts/noto/OFL-malayalam.txt"),
        ("Noto Sans Sinhala", "fonts/noto/OFL-sinhala.txt"),
        ("Noto Sans Thai", "fonts/noto/OFL-thai.txt"),
        ("Noto Sans Math", "fonts/noto/OFL-math.txt"),
        ("Noto Sans Symbols 2", "fonts/noto/OFL-symbols2.txt"),
        ("Noto Sans SC", "fonts/noto/OFL-sc.txt"),
        ("Noto Sans TC", "fonts/noto/OFL-tc.txt"),
        ("Noto Sans JP", "fonts/noto/OFL-jp.txt"),
        ("Noto Sans KR", "fonts/noto/OFL-kr.txt"),
    ];

    // Focus moves into a dialog when it opens, and back to the pages when it closes.
    private Dialog _focusedDialog;

    private double RenderScale => _zoom * CssPerPoint * CanvasInterop.DevicePixelRatio();

    private string ThemeIcon => _theme switch { "light" => "sun", "dark" => "moon", _ => "system" };

    private string SearchStatus =>
        string.IsNullOrWhiteSpace(_searchedFor) ? ""
        : _searching ? T("{0} found, page {1} of {2}", _hits.Count, _searchPagesDone, _doc?.PageCount)
        : _hits.Count == 0 ? T("No matches")
        : T("{0} of {1}", _currentHit + 1, _hits.Count);

    private (double Width, double Height) CssSize(ViewerPage page) =>
        (Math.Round(page.Width * _zoom * CssPerPoint, 2), Math.Round(page.Height * _zoom * CssPerPoint, 2));

    private static string Px(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "px";
    private static string Pct(double v) => (v * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";
    /// <summary>A fraction of the page for a data attribute viewer.js reads (a vertex handle's place).</summary>
    private static string Frac(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
    private static string Percent(double zoom) => Math.Round(zoom * 100).ToString(CultureInfo.InvariantCulture) + "%";

    protected override void OnInitialized()
    {
        ReadFrameUrl();
        ReadRenderWorkerFlag();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _self = DotNetObjectReference.Create(this);
            _module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/viewer.js?v=15");
            if (Embedded) await UseLocaleAsync(LocaleOfUrl());
            await _module.InvokeVoidAsync("init", _self, "pages", !Embedded, IsInline);
            if (Embedded)
            {
                // Nothing is kept in the browser's storage: the viewer's origin is shared by every host page.
                CanvasInterop.SetTheme(_config.Theme);
                _canFullscreen = CanvasInterop.CanFullscreen();
                if (Listening) await _module.InvokeVoidAsync("initEmbed", _self, _frame!.Origin, EmbedProtocol.Ready());
            }
            else
            {
                _theme = CanvasInterop.ReadSetting("theme") is "light" or "dark" ? CanvasInterop.ReadSetting("theme")! : "system";
                // A phone starts with the drawer closed: it would cover the first page.
                _sidebarOpen = !CanvasInterop.IsNarrow() && CanvasInterop.ReadSetting("sidebar") != "closed";
                CanvasInterop.SetTheme(_theme);
                _status = T("Ready");
            }
            _canUseLocalFonts = CanvasInterop.HasLocalFonts();
            _engineInfo = $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription}. " +
                          $"Engine: PdfEngine.Vector with the Skia backend (SkiaSharp {typeof(SkiaSharp.SKCanvas).Assembly.GetName().Version}).";
            StateHasChanged();
            return;
        }
        FocusAfterRender();
        if (_focusSelected)
        {
            _focusSelected = false;
            CanvasInterop.FocusSelectedAnnotation();
        }
        RedrawTextEditIfZoomed();
        if (_observeThumbs)
        {
            _observeThumbs = false;
            CanvasInterop.ObserveThumbnails();
        }
        ReportView();
        await DrawStampPreviewAsync();
        if (_layoutChanged)
        {
            _layoutChanged = false;
            CanvasInterop.ObservePages();
            if (ShowingThumbnails) CanvasInterop.ObserveThumbnails();
        }
        // A document just opened: its first fit must not move the view away from page 1. Any
        // navigation before that (a host's gotoLocation, a search hit, a link) clears _scrollToStart.
        if (_scrollToStart) _rescale = null;
        if (_rescale is double ratio)
        {
            _rescale = null;
            CanvasInterop.RescaleScroll(ratio);
        }
        bool refitted = false;
        if (_refit)
        {
            _refit = false;
            refitted = Refit();
            if (refitted) StateHasChanged();
        }
        if (_scrollToStart && !refitted)
        {
            _scrollToStart = false;
            CanvasInterop.ScrollToPage(1, 0, smooth: false);
            // The keyboard starts on the pages; in a host page only when it asks (focusOnRendering).
            if (!Embedded && _dialog == Dialog.None) CanvasInterop.FocusElement("pages", select: false);
        }
        if (_focusEditor)
        {
            _focusEditor = false;
            CanvasInterop.FocusElement("annot-editor-text", select: false);
        }
        if (_dialog != _focusedDialog)
        {
            _focusedDialog = _dialog;
            CanvasInterop.FocusElement(_dialog switch { Dialog.Help => "dialog-close", Dialog.Password => "password-input", Dialog.Link => "link-cancel", Dialog.CustomStamp => "stamp-pick", _ => "pages" }, select: false);
        }
        _ = PumpAsync();
    }

    // ---------------------------------------------------------------- opening

    private void PickFile() => CanvasInterop.PickFile();

    private async Task OpenSampleAsync()
    {
        _loading = true;
        _loadingText = "Writing the engine tour…";
        StateHasChanged();
        await Task.Delay(1);
        byte[] bytes = DemoDocument.Create();
        await OpenAsync(bytes, "Engine tour (generated in your browser).pdf", null);
    }

    [JSInvokable]
    public void OnFileReading(string name)
    {
        _loading = true;
        _loadingText = T("Reading {0}…", name);
        _status = _loadingText;
        StateHasChanged();
    }

    [JSInvokable]
    public void OnFileRejected(string name, string reason)
    {
        _loading = false;
        _error = $"{name}: {reason}";
        StateHasChanged();
    }

    [JSInvokable]
    public Task OnFileOpened(string name, byte[] bytes) => OpenAsync(bytes, name, null);

    private Task OpenAsync(byte[] bytes, string name, string? password) =>
        OpenWithAsync(() => ViewerDocument.OpenAsync(bytes, password, Options), name, bytes, null);

    /// <summary>Opens a file that the host page serves by ranges: the first pages show before the rest of the file arrives.</summary>
    private Task OpenRangedAsync(RangedFile file, string name, string? password) =>
        OpenWithAsync(() => ViewerDocument.OpenRangedAsync(file.Reader, password, Options, file.Options), name, null, file);

    /// <summary>A file read by ranges through the host page, and what came with its open message.</summary>
    private sealed record RangedFile(EmbedRangeReader Reader, PdfEngine.Vector.Parsing.PdfRangedOptions Options);

    private RangedFile? _pendingRange;

    // Opens that overlap: only the latest may show its document or report to the host.
    private readonly ViewerOpenSequence _opens = new();

    private async Task OpenWithAsync(Func<Task<ViewerDocument>> open, string name, byte[]? bytes, RangedFile? ranged)
    {
        int ticket = _opens.Begin();
        int request = _openRequest; // the host's request this open answers (0 in the demo)
        _loading = true;
        _loadingText = T("Opening {0}…", name);
        _status = _loadingText;
        _error = null;
        StateHasChanged();
        await Task.Delay(1);

        var clock = Stopwatch.StartNew();
        ViewerDocument? opened;
        try
        {
            // A newer open (or a cancel) before this one ends: its document is disposed, its error dropped.
            opened = await _opens.RunAsync(ticket, open);
        }
        catch (ViewerOpenException ex) when (ex.Failure is ViewerOpenFailure.PasswordRequired or ViewerOpenFailure.WrongPassword && _hostPassword && request != 0)
        {
            // The host page gave the password and it does not open the file: its previewFile rejects; the reader is not asked.
            _hostPassword = false;
            ranged?.Reader.Close();
            FailOpen(request, EmbedErrors.WrongPassword, $"The password given does not open {name}.");
            _error = T("{0}: the password the page gave does not open it.", name);
            _loading = false;
            _status = _doc == null ? T("Ready") : Count(_doc.PageCount, "{0} page", "{0} pages");
            StateHasChanged();
            return;
        }
        catch (ViewerOpenException ex) when (ex.Failure is ViewerOpenFailure.PasswordRequired or ViewerOpenFailure.WrongPassword)
        {
            _passwordWasWrong = ex.Failure == ViewerOpenFailure.WrongPassword;
            _pendingBytes = bytes;
            _pendingRange = ranged;
            _pendingName = name;
            _password = "";
            _passwordPrompt = ex.Failure == ViewerOpenFailure.WrongPassword ? T("That password does not open {0}. Try again.", name) : T("{0} is protected by a password.", name);
            _dialog = Dialog.Password;
            _loading = false;
            _status = T("Password required");
            StateHasChanged();
            return;
        }
        catch (ViewerOpenException ex)
        {
            ranged?.Reader.Close();
            FailOpen(request, EmbedErrors.FromOpenFailure(ex.Failure), ex.Message);
            _error = $"{name}: {T(ex.Message)}" + (ex.Detail.Length > 0 && ex.Failure == ViewerOpenFailure.NotReadable ? $" (Engine detail: {ex.Detail}.)" : "");
            _loading = false;
            _status = _doc == null ? T("Ready") : Count(_doc.PageCount, "{0} page", "{0} pages");
            StateHasChanged();
            return;
        }
        if (opened is not { } doc)
        {
            ranged?.Reader.Close();
            return;
        }
        var openTime = clock.Elapsed;

        await CloseDocumentAsync();
        if (!_opens.IsCurrent(ticket))
        {
            // Replaced while the shown document closed.
            ranged?.Reader.Close();
            await doc.DisposeAsync();
            return;
        }
        _doc = doc;
        _docReader = ranged?.Reader;
        _fileName = name;
        _currentPage = 1;
        _panel = Panel.Outline;
        _noticeDismissed = false;
        _notice = null;
        _loadingRest = false;
        _restBackoff.Reset();
        _renderingDoneSent = false;
        _reportedMissing.Clear();
        _firstPageMs = 0;
        _openedAt = clock;
        if (doc.IsComplete)
        {
            await FinishOpenAsync(doc);
        }
        else
        {
            // Read by ranges: pages draw now; edits, the outline and search wait for the whole file.
            StopEdits();
            _outline = [];
            _docReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            doc.Completed += () => _ = InvokeAsync(() => OnDocumentCompletedAsync(doc));
            // Pages not read yet are laid out at the first page's size; one read at another size moves the layout.
            doc.PagesChanged += () => _ = InvokeAsync(() => OnPagesChanged(doc));
        }
        _query = _query.Trim();
        _loading = false;
        _status = Embedded ? Count(doc.PageCount, "{0} page", "{0} pages") : $"{doc.PageCount} {(doc.PageCount == 1 ? "page" : "pages")}, opened in {openTime.TotalMilliseconds:0} ms" +
                  (doc.WasRepaired ? " (damaged file, repaired)" : "") +
                  (doc.IsComplete ? "" : $", {Megabytes(doc.LoadedBytes)} of {Megabytes(doc.FileSize)} read");
        if (Embedded) EmbedOpened(request);
        // Fit again once the side panel is laid out beside the pages.
        Refit();
        _refit = true;
        _layoutChanged = true;
        _scrollToStart = !IsInline;
        StateHasChanged();
        await Task.Delay(1);
        if (!string.IsNullOrWhiteSpace(_query)) await RestartSearchAsync(rerun: true);
    }

    // As the find box: no form, so that Enter also works in a sandboxed frame.
    private Task OnPasswordKey(KeyboardEventArgs e) =>
        e.Key == "Enter" && !e.Repeat && !e.IsComposing ? SubmitPasswordAsync() : Task.CompletedTask;

    private async Task SubmitPasswordAsync()
    {
        if (_dialog != Dialog.Password) return;
        _dialog = Dialog.None;
        string password = _password;
        if (_pendingBytes is { } bytes)
        {
            _password = "";
            _pendingBytes = null;
            await OpenAsync(bytes, _pendingName, password);
        }
        else if (_pendingRange is { } ranged)
        {
            _password = "";
            _pendingRange = null;
            _openingReader = ranged.Reader;
            await OpenRangedAsync(ranged, _pendingName, password);
            if (_openingReader == ranged.Reader) _openingReader = null;
        }
    }

    // ---------------------------------------------------------------- range loading

    private EmbedRangeReader? _docReader;      // the shown document's, when it is read by ranges
    private TaskCompletionSource? _docReady;   // set when a ranged document is complete and its edits are read
    private bool _loadingRest, _renderingDoneSent;
    private readonly HashSet<int> _reportedMissing = [];   // pages whose PAGE_CONTENT_MISSING was sent
    private double _firstPageMs;
    private Stopwatch? _openedAt;

    private static string Megabytes(long bytes) => (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>What needs the whole file: the annotations and form fields, the outline, a signed file's notice.</summary>
    private async Task FinishOpenAsync(ViewerDocument doc)
    {
        _docBytes = doc.OriginalBytes;
        await StartEditsAsync(doc, readOnly: Embedded && _openReadOnly);
        _outline = await doc.GetOutlineAsync();
        if (doc.EditRestriction is { } restriction && !(Embedded && _openReadOnly) && (_config.HasAnnotationTools || _config.EnableFormFilling))
        {
            // A signed or certified file that may not be changed (or only partly): the reader is told why.
            _noticeIsFonts = false;
            _notice = T(restriction);
        }
    }

    /// <summary>A ranged document's page sizes (or, for a damaged page tree, its page count) changed: the pages are laid out again.</summary>
    private void OnPagesChanged(ViewerDocument doc)
    {
        if (_doc != doc) return;
        _currentPage = Math.Clamp(_currentPage, 1, Math.Max(1, doc.PageCount));
        // Bitmaps drawn before may be of another size, or of another page: all are drawn again.
        foreach (var page in _drawn.Keys) CanvasInterop.ClearPage(page);
        _cache.Clear();
        _drawn.Clear();
        _failed.Clear();
        _thumbsDrawn.Clear();
        _layoutChanged = true;
        StateHasChanged();
        _ = PumpAsync();
    }

    /// <summary>A ranged document is complete: everything that waited for the whole file is read now.</summary>
    private async Task OnDocumentCompletedAsync(ViewerDocument doc)
    {
        if (_doc != doc) return;
        try
        {
            await FinishOpenAsync(doc);
            if (Embedded && _config.HasSidePanel && _config.ShowBookmarks && _outline.Count > 0 && !CanvasInterop.IsNarrow())
            {
                _sidebarOpen = true;
                _panel = Panel.Outline;
                _refit = true;
            }
            _status = Embedded ? Count(doc.PageCount, "{0} page", "{0} pages") : $"{doc.PageCount} {(doc.PageCount == 1 ? "page" : "pages")}, {Megabytes(doc.FileSize)} read" +
                      (doc.RangeStatistics is { } r ? $" in {r.Requests} range requests" : "") +
                      (_firstPageMs > 0 ? $", first page in {_firstPageMs:0} ms" : "");
            if (Embedded && _documentId != 0) RestartAutoSave();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException)
        {
            _status = T("The document's annotations or outline could not be read ({0}).", ex.GetType().Name);
        }
        finally
        {
            _docReady?.TrySetResult();
        }
        StateHasChanged();
        if (!string.IsNullOrWhiteSpace(_query)) await RestartSearchAsync(rerun: true);
    }

    // Tries again to read the rest after a failure, with a growing wait; stops after a few failures.
    private readonly ViewerRetryBackoff _restBackoff = new();

    /// <summary>
    /// After the first page of a ranged document is drawn: the rest of the file is read in the
    /// background. After a failure the next page drawn tries again only once the backoff allows,
    /// and the read resumes where it stopped; after a few failures only the reader's "Try again" does.
    /// </summary>
    private async Task LoadRestAsync(ViewerDocument doc)
    {
        if (_loadingRest || doc.IsComplete || !_restBackoff.CanTry) return;
        _loadingRest = true;
        var completion = doc.EnsureCompleteAsync();
        while (!completion.IsCompleted && _doc == doc)
        {
            _status = Embedded ? Count(doc.PageCount, "{0} page", "{0} pages") : $"{doc.PageCount} pages, {Megabytes(doc.LoadedBytes)} of {Megabytes(doc.FileSize)} read" +
                      (_firstPageMs > 0 ? $", first page in {_firstPageMs:0} ms" : "");
            StateHasChanged();
            await Task.WhenAny(completion, Task.Delay(500));
        }
        try
        {
            await completion;
            if (_doc == doc) _restBackoff.Reset();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException)
        {
            if (_doc != doc) return;
            _loadingRest = false;
            var wait = _restBackoff.Failed();
            string why = ex is ViewerOpenException open ? T(open.Message) : T("The rest of the file could not be read ({0}).", ex.GetType().Name);
            _status = _restBackoff.GaveUp
                ? why + " " + T("Pages already read still show. Choose Try again to read the rest.")
                : why + " " + T("Pages already read still show; trying again in {0} s.", Math.Round(wait.TotalSeconds));
            StateHasChanged();
        }
    }

    /// <summary>The reader's "Try again" after the background read gave up.</summary>
    private Task RetryLoadRestAsync()
    {
        if (_doc is not { IsComplete: false } doc) return Task.CompletedTask;
        _restBackoff.Reset();
        return LoadRestAsync(doc);
    }

    /// <summary>Waits until the shown document is complete and its edits are read (at once for a document opened whole).</summary>
    private async Task WaitReadyAsync(ViewerDocument doc)
    {
        if (doc.IsComplete && _docReady is not { Task.IsCompleted: false }) return;
        _ = LoadRestAsync(doc);
        await doc.EnsureCompleteAsync();
        if (_docReady is { } ready) await ready.Task;
    }

    private void CancelPassword()
    {
        FailOpen(_openRequest, _passwordWasWrong ? EmbedErrors.WrongPassword : EmbedErrors.PasswordRequired,
            _passwordWasWrong ? "The password given does not open this PDF." : "This PDF is protected by a password.");
        _dialog = Dialog.None;
        _pendingBytes = null;
        // A ranged file waiting for its password: its requests end.
        _pendingRange?.Reader.Close();
        _pendingRange = null;
        _password = "";
        _status = _doc == null ? T("Ready") : _status;
    }

    private async Task CloseDocumentAsync()
    {
        _searchCts?.Cancel();
        ClearSearchResults();
        _searchedFor = "";
        _searchId++; // a host's search objects belong to the document that is closing
        foreach (var page in _drawn.Keys) CanvasInterop.ClearPage(page);
        _drawn.Clear();
        _failed.Clear();
        _visible.Clear();
        _cache.Clear();
        _renderTimes.Clear();
        ForgetSelection();
        _linksByPage.Clear();
        _linksLoading.Clear();
        _linkBack.Clear();
        SyncLinkBack();
        _linksFor = null;
        _thumbsDrawn.Clear();
        _thumbsVisible.Clear();
        _docBytes = null;
        CloseInWorker();
        StopEdits();
        _docReady?.TrySetCanceled();
        _docReady = null;
        _docReader?.Close();
        _docReader = null;
        if (_doc != null) await _doc.DisposeAsync();
        _doc = null;
    }

    // ---------------------------------------------------------------- rendering

    [JSInvokable]
    public void OnViewport(int[] visible, int current, double[] inView)
    {
        _lastViewportTicks = Environment.TickCount64;
        ReportPagesInView(inView);
        _visible.Clear();
        foreach (int p in visible) _visible.Add(p);
        LoadLinks(visible);
        if (_textMode) _ = LoadParagraphsAsync();
        if (_doc != null && current != _currentPage && current >= 1 && current <= _doc.PageCount)
        {
            _currentPage = current;
            StateHasChanged();
        }
        // Far pages give their canvas memory back (their bitmaps stay in the cache for a while).
        foreach (var page in _drawn.Keys.ToList())
        {
            if (!_visible.Contains(page) && Math.Abs(page - _currentPage) > KeepDrawnPages)
            {
                CanvasInterop.ClearPage(page);
                _drawn.Remove(page);
            }
        }
        _ = PumpAsync();
    }

    [JSInvokable]
    public void OnResize()
    {
        if (_zoomMode != ZoomMode.Custom && Refit()) StateHasChanged();
        else _ = PumpAsync();
    }

    /// <summary>Draws the pages in view that are not drawn at the current scale, nearest the current page first.</summary>
    private async Task PumpAsync()
    {
        if (_pumping || _doc == null) return;
        _pumping = true;
        var doc = _doc;
        try
        {
            while (_doc == doc)
            {
                double scale = RenderScale;
                bool night = _night;
                int page = _visible
                    .Where(p => !(_drawn.TryGetValue(p, out var d) && d == (scale, night)) && !_failed.Contains((p, scale, night)))
                    .OrderBy(p => Math.Abs(p - _currentPage)).ThenBy(p => p)
                    .FirstOrDefault();
                if (page == 0)
                {
                    // The pages in view are drawn: then the thumbnails in the side panel's view.
                    int thumb = NextThumbnail();
                    if (thumb == 0)
                    {
                        if (NextPageText() is not (> 0 and var read)) break;
                        await Task.Delay(ScrollIdleMs);
                        if (_doc == doc && _visible.Contains(read)) await ReadPageTextAsync(doc, read);
                        continue;
                    }
                    long rest = Environment.TickCount64 - _lastViewportTicks;
                    if (rest < ScrollIdleMs)
                    {
                        await Task.Delay((int)(ScrollIdleMs - rest) + 1);
                        continue;
                    }
                    await DrawThumbnailAsync(doc, thumb);
                    await Task.Delay(1);
                    continue;
                }

                bool inWorker = await WorkerServesAsync(doc);
                if (_doc != doc) break;
                int textWithoutFont = 0, imagesNotDecoded = 0;
                bool drawnByWorker = false;
                if (inWorker)
                {
                    // Drawn by the render worker: nothing waits for the view to rest, as this thread stays free.
                    var sent = doc.Bytes;
                    var shown = await RenderInWorkerAsync(page, scale, night);
                    if (_doc != doc)
                    {
                        if (shown != null) CanvasInterop.WorkerDiscard(page);
                        break;
                    }
                    if (shown != null)
                    {
                        // An edit replaces the bytes: a page rendered from the old ones is not shown.
                        if (!_visible.Contains(page) || RenderScale != scale || _night != night || !ReferenceEquals(doc.Bytes, sent))
                        {
                            CanvasInterop.WorkerDiscard(page);
                            continue;
                        }
                        CanvasInterop.WorkerDraw(page);
                        Measure(page, shown.InterpretMs, shown.DrawMs, shown.Width, shown.Height);
                        (textWithoutFont, imagesNotDecoded) = (shown.TextWithoutFont, shown.ImagesNotDecoded);
                        drawnByWorker = true;
                    }
                    // Otherwise the worker could not draw the page, or stopped: it is drawn here.
                }
                if (!drawnByWorker)
                {
                    if (!_cache.TryGet(page, scale, night, out var bitmap))
                    {
                        // While the reader scrolls, nothing new starts: a page's interpretation runs on
                        // this (the only) thread, so it waits until the view rests for ScrollIdleMs.
                        long since = Environment.TickCount64 - _lastViewportTicks;
                        if (since < ScrollIdleMs && _drawn.Count > 0)
                        {
                            await Task.Delay((int)(ScrollIdleMs - since) + 1);
                            continue;
                        }
                        try
                        {
                            // Drawn in strips, yielding to the browser between them; a page that leaves
                            // the view (or a zoom or night change) stops it, and the next page starts.
                            var drawn = await doc.RenderPageInStripsAsync(page, scale, night, async () =>
                            {
                                await Task.Delay(1);
                                return _doc == doc && _visible.Contains(page) && RenderScale == scale && _night == night;
                            });
                            if (drawn == null) continue;
                            bitmap = drawn;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException)
                        {
                            // Diagnostics name the failure type only, never document content.
                            _failed.Add((page, scale, night));
                            _status = ViewerRenderFailure.IsTooLarge(ex) ? T("Page {0} is too large to show.", page) : T("Page {0} could not be drawn ({1}).", page, ex.GetType().Name);
                            StateHasChanged();
                            continue;
                        }
                        if (_doc != doc) break;
                        _cache.Add(page, scale, night, bitmap);
                        Measure(page, bitmap.BuildTime.TotalMilliseconds, bitmap.RasterTime.TotalMilliseconds, bitmap.Width, bitmap.Height);
                    }
                    CanvasInterop.DrawPage(page, bitmap.Pixels, bitmap.Width, bitmap.Height);
                    (textWithoutFont, imagesNotDecoded) = (bitmap.TextRegionsWithoutFont, bitmap.ImagesNotDecoded);
                }
                _drawn[page] = (scale, night);
                if (!_renderingDoneSent && _openedAt != null)
                {
                    _renderingDoneSent = true;
                    Emit(EmbedEvents.AppRenderingDone, w =>
                    {
                        w.WriteNumber("pageNumber", page);
                        w.WriteNumber("ms", Math.Round(_openedAt.Elapsed.TotalMilliseconds));
                        w.WriteNumber("bytesRead", doc.LoadedBytes);
                        w.WriteNumber("fileSize", doc.FileSize);
                        w.WriteBoolean("ranged", !doc.IsComplete || doc.RangeStatistics != null);
                    });
                }
                if (!doc.IsComplete)
                {
                    // A file read by ranges: the first page is on screen, the rest of the file follows.
                    if (_firstPageMs == 0 && _openedAt != null)
                    {
                        _firstPageMs = _openedAt.Elapsed.TotalMilliseconds;
                        if (Listening) CanvasInterop.MarkFirstPage(_firstPageMs, doc.LoadedBytes);
                    }
                    _ = LoadRestAsync(doc);
                }
                if ((textWithoutFont > 0 || imagesNotDecoded > 0) && _reportedMissing.Add(page))
                {
                    // The host learns that the page is not complete, whichever page the reader is on. Counts only.
                    Emit(EmbedEvents.PageContentMissing, w =>
                    {
                        w.WriteNumber("pageNumber", page);
                        w.WriteNumber("imagesNotDrawn", imagesNotDecoded);
                        w.WriteNumber("textNotDrawn", textWithoutFont);
                    });
                }
                if (page == _currentPage) ShowPageNotices(textWithoutFont, imagesNotDecoded);
                // Let the browser paint before the next page.
                await Task.Delay(1);
            }
        }
        catch (ObjectDisposedException)
        {
            // The document was closed while a page was drawn.
        }
        finally
        {
            _pumping = false;
        }
    }

    private void Measure(int page, double interpretMs, double drawMs, int width, int height)
    {
        double ms = interpretMs + drawMs;
        CanvasInterop.MarkRender(page, interpretMs, drawMs);
        _renderTimes.Add(ms);
        double median = _renderTimes.Order().ElementAt(_renderTimes.Count / 2);
        _perf = $"Page {page}: {ms:0} ms (interpret {interpretMs:0}, draw {drawMs:0}), " +
                $"{width}×{height} px; median {median:0} ms over {_renderTimes.Count}" +
                (_worker == WorkerState.Ready ? " (render worker)" : "");
        StateHasChanged();
    }

    private void ShowPageNotices(int textRegionsWithoutFont, int imagesNotDecoded)
    {
        if (_noticeDismissed || _notice != null) return;
        if (textRegionsWithoutFont > 0 && !_localFontsLoaded)
        {
            _noticeIsFonts = true;
            // Shown only for text that the bundled fonts (Liberation, then Noto by script) do not cover either.
            _notice = T("Some text on this page uses fonts that the PDF does not embed and that the viewer's own fonts do not cover, so that text is missing.") +
                      (_canUseLocalFonts ? " " + T("This browser can let the page read your device's fonts (they stay on your device).") : " " + T("Chrome and Edge can lend the page your device's fonts."));
            StateHasChanged();
        }
        else if (imagesNotDecoded > 0)
        {
            _noticeIsFonts = false;
            _notice = T("An image on this page is missing: it is damaged, too large for this viewer, or in a format that it cannot read.");
            StateHasChanged();
        }
    }

    private void DismissNotice()
    {
        _notice = null;
        _noticeDismissed = true;
    }

    private void Redraw()
    {
        // Pages keep their old bitmap, stretched, until the new one is drawn.
        _failed.Clear();
        _ = PumpAsync();
    }

    // ---------------------------------------------------------------- navigation and zoom

    private void GoToPage(int page)
    {
        if (_doc == null) return;
        page = Math.Clamp(page, 1, _doc.PageCount);
        _currentPage = page;
        _scrollToStart = false; // asked for a page: the first fit must not move back to page 1
        CanvasInterop.ScrollToPage(page, 0, smooth: false);
    }

    private void OnPageInput(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int page)) GoToPage(page);
        else StateHasChanged();
    }

    private void SelectPageInput() => CanvasInterop.FocusElement("page-input", select: true);

    /// <summary>Recomputes a fit zoom from the view size; true when it changed.</summary>
    private bool Refit()
    {
        if (_doc == null || _zoomMode == ZoomMode.Custom) return false;
        var size = CanvasInterop.ViewportSize();
        double width = Math.Max(100, size[0]), height = Math.Max(100, size[1]);
        // Two columns share the width, with the gap between pages (16 px in app.css) between them.
        if (_twoColumns && _doc.PageCount > 1) width = Math.Max(50, (width - 16) / 2);
        double maxWidth = _doc.Pages.Max(p => p.Width);
        var current = _doc.Pages[Math.Clamp(_currentPage, 1, _doc.PageCount) - 1];
        double zoom = width / (maxWidth * CssPerPoint);
        // In line, the host page scrolls and the frame is as tall as the document: no height to fit.
        if (_zoomMode == ZoomMode.FitPage && !IsInline)
            zoom = Math.Min(width / (current.Width * CssPerPoint), height / (current.Height * CssPerPoint));
        return SetZoom(Math.Clamp(zoom, MinZoom, MaxZoom), _zoomMode);
    }

    private bool SetZoom(double zoom, ZoomMode mode)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _zoomMode = mode;
        if (Math.Abs(zoom - _zoom) < 1e-4) return false;
        _rescale = zoom / _zoom;
        _zoom = zoom;
        Redraw();
        return true;
    }

    private void ZoomIn() => SetZoom(ZoomPresets.FirstOrDefault(p => p > _zoom + 1e-3, Math.Min(MaxZoom, _zoom * 1.25)), ZoomMode.Custom);

    private void ZoomOut() => SetZoom(ZoomPresets.Reverse().FirstOrDefault(p => p < _zoom - 1e-3, Math.Max(MinZoom, _zoom / 1.25)), ZoomMode.Custom);

    private void OnZoomSelect(ChangeEventArgs e)
    {
        switch (e.Value?.ToString())
        {
            case "fit-width":
                _zoomMode = ZoomMode.FitWidth;
                Refit();
                break;
            case "fit-page":
                _zoomMode = ZoomMode.FitPage;
                Refit();
                break;
            case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double z):
                SetZoom(z, ZoomMode.Custom);
                break;
        }
    }

    private void ToggleSidebar()
    {
        _sidebarOpen = !_sidebarOpen;
        // On a phone the panel is a drawer over the pages: opening it there is not a preference to keep.
        if (!Embedded && !CanvasInterop.IsNarrow()) CanvasInterop.WriteSetting("sidebar", _sidebarOpen ? "open" : "closed");
        if (_sidebarOpen && _panel == Panel.Thumbnails) ShowThumbnails();
        _refit = true;
    }

    /// <summary>On a phone, the drawer closes once the reader has picked a place to go, so the page shows.</summary>
    private void CloseDrawer()
    {
        if (_sidebarOpen && CanvasInterop.IsNarrow()) _sidebarOpen = false;
    }

    private void GoToBookmark(ViewerOutlineItem item)
    {
        if (item.Page is not int page) return;
        Emit(EmbedEvents.BookmarkItemClick, w =>
        {
            w.WriteString("title", item.Title);
            w.WriteString("fileName", _fileName);
        });
        GoToPageFromPanel(page);
    }

    private void GoToPageFromPanel(int page)
    {
        GoToPage(page);
        CloseDrawer();
    }

    // ---------------------------------------------------------------- phone toolbar (app.css, max-width 760px)

    private bool _searchOpen;        // phones: the search field is open in the toolbar row
    private bool _moreOpen;          // the "More commands" menu (only its button, shown on phones, opens it)
    private string? _focusAfterRender;

    private void OpenSearch()
    {
        _searchOpen = true;
        _moreOpen = false;
        _focusAfterRender = "search-input";
    }

    /// <summary>Closes the phone search field; the search ends with it, as a find bar's does.</summary>
    private async Task CloseSearchAsync()
    {
        _searchOpen = false;
        _focusAfterRender = "search-toggle";
        if (_query.Length > 0 || _searchedFor.Length > 0)
        {
            _query = "";
            await RestartSearchAsync();
        }
    }

    private void ToggleMoreMenu()
    {
        _moreOpen = !_moreOpen;
        _focusAfterRender = _moreOpen ? "more-menu" : "more-button";
    }

    private void CloseMoreMenu(bool focusButton = true)
    {
        _moreOpen = false;
        if (focusButton) _focusAfterRender = "more-button";
    }

    /// <summary>Arrow keys, Home and End move between the menu's items; Tab leaves the menu and closes it.</summary>
    private void OnMoreMenuKey(KeyboardEventArgs e)
    {
        switch (e.Key)
        {
            case "ArrowDown" or "ArrowUp" or "Home" or "End": CanvasInterop.MoveMenuFocus("more-menu", e.Key); break;
            case "Tab": CloseMoreMenu(focusButton: false); break;
        }
    }

    /// <summary>Moves the focus where the last change asked for it, once the element is rendered.</summary>
    private void FocusAfterRender()
    {
        if (_focusAfterRender is not { } id) return;
        _focusAfterRender = null;
        if (id == "more-menu") CanvasInterop.MoveMenuFocus(id, "Home");
        else CanvasInterop.FocusElement(id, select: false);
    }

    private void ToggleNight()
    {
        _night = !_night;
        _thumbsDrawn.Clear();
        Redraw();
    }

    private void CycleTheme()
    {
        _theme = _theme switch { "system" => "light", "light" => "dark", _ => "system" };
        CanvasInterop.SetTheme(_theme);
        if (!Embedded) CanvasInterop.WriteSetting("theme", _theme);
    }

    private bool _canFullscreen;

    private static void ToggleFullscreen() => CanvasInterop.ToggleFullscreen();

    // ---------------------------------------------------------------- search

    // Enter is handled here and not by a form's submit: an embedding page's sandbox has no
    // allow-forms, and the browser then drops the submit before any event (index.html?embed=1).
    private Task OnSearchKey(KeyboardEventArgs e) =>
        e.Key == "Enter" && !e.IsComposing ? SearchOrNextAsync(back: e.ShiftKey) : Task.CompletedTask;

    private async Task SearchOrNextAsync(bool back)
    {
        string query = _query.Trim();
        if (query.Length > 0 && query == _searchedFor && _hits.Count > 0)
            StepHit(back ? -1 : 1);
        else
            await RestartSearchAsync();
    }

    private void ClearSearchResults()
    {
        _hits.Clear();
        _hitsByPage.Clear();
        _currentHit = -1;
    }

    /// <summary>
    /// Starts the search for <see cref="_query"/>. A <paramref name="rerun"/> searches again for the
    /// same query because the document gained text or annotations: it keeps the search id, so a
    /// host's search object stays live, and does not report a new TEXT_SEARCH.
    /// </summary>
    private async Task RestartSearchAsync(bool rerun = false)
    {
        _searchCts?.Cancel();
        ClearSearchResults();
        _searchedFor = _query.Trim();
        if (!rerun)
        {
            _searchId++;
            if (_searchedFor.Length > 0) Emit(EmbedEvents.TextSearch, w => w.WriteString("searchedText", _searchedFor));
        }
        var doc = _doc;
        if (doc == null || _searchedFor.Length == 0)
        {
            _searching = false;
            StateHasChanged();
            return;
        }
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _searching = true;
        _searchPagesDone = 0;
        _panel = Panel.Results;
        StateHasChanged();
        var clock = Stopwatch.StartNew();
        try
        {
            var progress = new Immediate<int>(p =>
            {
                _searchPagesDone = p;
                PostSearchUpdate();
                StateHasChanged();
            });
            await foreach (var hit in doc.SearchAsync(_searchedFor, _matchCase, wholeWord: false, progress, cts.Token))
            {
                int index = _hits.Count;
                _hits.Add(hit);
                if (!_hitsByPage.TryGetValue(hit.Page, out var list)) _hitsByPage[hit.Page] = list = new();
                list.Add((hit, index));
                if (index == 0) SelectHit(0);
            }
            _status = Embedded ? SearchStatus : $"Searched {doc.PageCount} {(doc.PageCount == 1 ? "page" : "pages")} in {clock.Elapsed.TotalMilliseconds:0} ms";
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _status = T("Search stopped ({0}).", ex.GetType().Name);
        }
        finally
        {
            if (_searchCts == cts)
            {
                _searching = false;
                PostSearchUpdate();
            }
            StateHasChanged();
        }
    }

    private void StepHit(int step)
    {
        if (_hits.Count == 0) return;
        SelectHit(((_currentHit < 0 ? 0 : _currentHit + step) % _hits.Count + _hits.Count) % _hits.Count);
    }

    private void SelectHit(int index)
    {
        if (_doc == null || index < 0 || index >= _hits.Count) return;
        _currentHit = index;
        var hit = _hits[index];
        double offset = hit.Rects.Count > 0 ? hit.Rects[0].Y * _zoom * CssPerPoint : 0;
        _currentPage = hit.Page;
        _scrollToStart = false;
        CanvasInterop.ScrollToPage(hit.Page, offset, smooth: false);
        if (!_searching) PostSearchUpdate();
        StateHasChanged();
    }

    // ---------------------------------------------------------------- shortcuts

    [JSInvokable]
    public async Task OnShortcut(string action)
    {
        switch (action)
        {
            case "open": if (!Embedded) PickFile(); break;
            case "select-all": await SelectAllOnPageAsync(); break;
            case "find":
                if (_doc == null) break;
                _searchOpen = true;   // phones: the field is behind a button
                CanvasInterop.FocusElement("search-input", select: true);
                _focusAfterRender = "search-input";
                break;
            case "find-next": StepHit(1); break;
            case "find-previous": StepHit(-1); break;
            case "undo": Undo(); break;
            case "redo": Redo(); break;
            case "delete": DeleteSelected(); break;
            case "save": await SaveAsync("shortcut"); break;
            case "escape":
                if (_dialog == Dialog.Password) CancelPassword();
                else if (_dialog == Dialog.Link) CancelPendingLink();
                else if (_dialog == Dialog.CustomStamp) await CloseCustomStampDialogAsync();
                else if (_dialog != Dialog.None) _dialog = Dialog.None;
                else if (_moreOpen) CloseMoreMenu();
                else if (_doc != null && _sidebarOpen && CanvasInterop.IsNarrow()) CloseDrawer();
                else if (_searchOpen && CanvasInterop.IsNarrow()) await CloseSearchAsync();
                else if (_editingId != null) CancelEditing();
                else if (_selectedId != null) Unselect(user: true);
                else if (_tool != Tool.Select) SetTool(Tool.Select);
                else if (_selection is { IsEmpty: false }) ClearSelection();
                else if (_searchedFor.Length > 0)
                {
                    _query = "";
                    await RestartSearchAsync();
                }
                else if (_frame?.Mode == EmbedMode.LightBox) Post(EmbedProtocol.Close());
                break;
            case "zoom-in": if (_doc != null) ZoomIn(); break;
            case "zoom-out": if (_doc != null) ZoomOut(); break;
            case "fit-width": _zoomMode = ZoomMode.FitWidth; Refit(); break;
            case "fit-page": _zoomMode = ZoomMode.FitPage; Refit(); break;
            case "next-page": GoToPage(_currentPage + 1); break;
            case "previous-page": GoToPage(_currentPage - 1); break;
            case "first-page": GoToPage(1); break;
            case "back": GoBackByLink(); break;
            case "last-page": GoToPage(_doc?.PageCount ?? 1); break;
            case "toggle-theme": CycleTheme(); break;
            case "toggle-night": ToggleNight(); break;
            case "toggle-sidebar": if (_doc != null && _config.HasSidePanel) ToggleSidebar(); break;
            case "help": if (!Embedded) _dialog = _dialog == Dialog.Help ? Dialog.None : Dialog.Help; break;
        }
        StateHasChanged();
    }

    // ---------------------------------------------------------------- device fonts

    private async Task UseLocalFontsAsync()
    {
        if (_module == null || _doc == null) return;
        try
        {
            Directory.CreateDirectory(LocalFontDirectory);
            _localFontCount = 0;
            _status = T("Reading your device's fonts…");
            StateHasChanged();
            int found = await _module.InvokeAsync<int>("loadLocalFonts", LocalFontFamilies, 96 * 1024 * 1024);
            if (_localFontCount == 0)
            {
                _notice = found < 0 ? T("The browser did not allow the page to read your fonts.") : T("None of the fonts the engine substitutes with were found on this device.");
                StateHasChanged();
                return;
            }
            _localFontsLoaded = true;
            _lentFonts = new SkiaFontSource(SystemFontCatalog.ForDirectory(LocalFontDirectory));
            await _doc.UseFontsAsync(_lentFonts);
            _cache.Clear();
            _drawn.Clear();
            _failed.Clear();
            _notice = null;
            _status = T("Using {0} font files from this device (kept in this tab's memory only).", _localFontCount);
            StateHasChanged();
            _ = PumpAsync();
        }
        catch (JSException)
        {
            _notice = T("The browser did not allow the page to read your fonts.");
            StateHasChanged();
        }
    }

    /// <summary>One font file from the device, written to the runtime's in-memory file system for the font catalog.</summary>
    [JSInvokable]
    public void OnLocalFont(string name, byte[] data)
    {
        if (data.Length < 12) return;
        // The catalog reads TrueType files and collections; CFF-flavoured OpenType ("OTTO") is skipped.
        uint tag = (uint)(data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3]);
        string? extension = tag switch { 0x00010000 or 0x74727565 => ".ttf", 0x74746366 => ".ttc", _ => null };
        if (extension == null) return;
        string safe = new(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        File.WriteAllBytes(Path.Combine(LocalFontDirectory, safe + extension), data);
        _localFontCount++;
    }

    public async ValueTask DisposeAsync()
    {
        _searchCts?.Cancel();
        try { StopRenderWorker(); }
        catch (System.Runtime.InteropServices.JavaScript.JSException) { }
        await DisposeTextEditAsync();
        if (_doc != null) await _doc.DisposeAsync();
        if (_module != null)
        {
            try { await _module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
        _self?.Dispose();
    }

    /// <summary>A progress sink that runs its callback at once (Progress&lt;T&gt; would post it).</summary>
    private sealed class Immediate<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
