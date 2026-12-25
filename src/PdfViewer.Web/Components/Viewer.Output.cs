using PdfViewer.Web.Engine.Embed;
using PdfViewer.Web.Interop;

namespace PdfViewer.Web.Components;

/// <summary>
/// Download and print. Download saves the bytes the viewer was given, unchanged, as a Blob in the
/// browser. Print renders every page to an image and prints the images through a hidden iframe:
/// the browser's print dialog sees pictures of the pages, not the PDF, so text in the printout is
/// not selectable and the quality is that of the images (<see cref="PrintDpi"/>).
/// </summary>
public sealed partial class Viewer
{
    /// <summary>Resolution of the page images sent to the printer.</summary>
    private const double PrintDpi = 150;

    /// <summary>Longest document printed from the browser; a longer one is downloaded and printed elsewhere.</summary>
    private const int MaxPrintPages = 500;

    private byte[]? _docBytes;
    private bool _printing;

    private string DownloadName => _fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? _fileName : _fileName + ".pdf";

    private async Task Download()
    {
        if (await DownloadCoreAsync() is { } failure && !IsQuietFailure(failure)) _error = T(failure);
    }

    private const string NoDocument = "No document is open.", DocumentClosed = "The document was closed.", AlreadyPrinting = "The document is being printed already.";

    /// <summary>Failures the toolbar does not show (they had no error before the SDK could ask why).</summary>
    private static bool IsQuietFailure(string failure) => failure is NoDocument or DocumentClosed or AlreadyPrinting;

    /// <summary>Downloads the PDF; null when it was saved, else why not (the toolbar shows it, the SDK's download() rejects with it).</summary>
    private async Task<string?> DownloadCoreAsync()
    {
        var doc = _doc;
        if (doc == null) return NoDocument;
        if (!doc.IsComplete)
        {
            // Read by ranges: the download is the whole file, so the rest is read first.
            _status = T("Reading the rest of the file…");
            StateHasChanged();
            try
            {
                await WaitReadyAsync(doc);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException)
            {
                return $"The file could not be read whole ({ex.GetType().Name}).";
            }
            if (_doc != doc) return DocumentClosed;
        }
        // The reader's annotations and form data go with it when the config asks (always in the demo),
        // and only when the document has all of them.
        if (_config.DownloadWithAnnotations)
        {
            bool ready = await WaitForEditsAsync();
            if (_doc != doc) return DocumentClosed;
            if (!ready)
            {
                NotSaved();
                return _error;
            }
        }
        CanvasInterop.DownloadBytes(_config.DownloadWithAnnotations ? doc.Bytes : doc.OriginalBytes, DownloadName);
        if (_config.DownloadWithAnnotations) _textDirty = false;
        _status = T("Saved {0}", DownloadName);
        Emit(EmbedEvents.DocumentDownload, w => w.WriteString("fileName", DownloadName));
        return null;
    }

    private async Task PrintAsync()
    {
        if (await PrintCoreAsync() is { } failure && !IsQuietFailure(failure)) _error = T(failure);
    }

    /// <summary>Prints; null once the browser's print dialog was shown, else why not (the toolbar shows it, the SDK's print() rejects with it).</summary>
    private async Task<string?> PrintCoreAsync()
    {
        var doc = _doc;
        if (doc == null) return NoDocument;
        if (_printing) return AlreadyPrinting;
        if (!doc.CanPrint) return "This document does not allow printing.";
        if (doc.PageCount > MaxPrintPages)
            return $"This document has more than {MaxPrintPages} pages, too many to print from the browser. Download it and print it from a PDF application.";
        _printing = true;
        try
        {
            // The pages printed are the document with every edit, a paragraph being edited included.
            if (!await WaitForEditsAsync())
            {
                _status = T("Not printed");
                return _error ?? "The document was not printed: the latest changes could not be written into it.";
            }
            CanvasInterop.PrintBegin();
            foreach (var page in doc.Pages)
            {
                _status = T("Preparing page {0} of {1} for printing…", page.Number, doc.PageCount);
                StateHasChanged();
                var bitmap = await doc.RenderPageAsync(page.Number, PrintDpi / 72, night: false, asOpened: !_config.PrintWithAnnotations);
                if (_doc != doc) return DocumentClosed;
                CanvasInterop.PrintAddPage(bitmap.Pixels, bitmap.Width, bitmap.Height, page.Width, page.Height);
                await CanvasInterop.PrintPending();
            }
            Emit(EmbedEvents.DocumentPrint, w => w.WriteString("fileName", DownloadName));
            _status = T("Printing…");
            StateHasChanged();
            await CanvasInterop.PrintRun(_fileName);
            _status = "";
            return null;
        }
        catch (ObjectDisposedException)
        {
            // The document was closed while it was prepared.
            return DocumentClosed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"Printing stopped ({ex.GetType().Name}).";
        }
        finally
        {
            _printing = false;
            StateHasChanged();
        }
    }
}
