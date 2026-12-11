using PdfEngine.Comparison;
using PdfEngine.Documents;
using PdfEngine.Rendering;
using PdfEngine.Text;

namespace PdfEngine.Comparison;

/// <summary>
/// Compares two PDF documents: word by word (<see cref="CompareTextAsync"/>), page text and pixels
/// (<see cref="CompareDocumentsAsync"/>), and as a picture that marks the pixels that differ
/// (<see cref="GenerateVisualDiffPageAsync"/>). It works with any engine: give it that engine's
/// renderer and text service, for example <c>SkiaPdfRenderer</c> and <c>PdfVectorTextService</c>.
/// </summary>
public sealed class PdfComparisonService : IPdfComparisonService
{
    private readonly IPdfRenderer _renderer;
    private readonly IPdfTextService _textService;

    /// <param name="renderer">Renders pages for the pixel comparison.</param>
    /// <param name="textService">Reads the pages' text.</param>
    public PdfComparisonService(IPdfRenderer renderer, IPdfTextService textService)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _textService = textService ?? throw new ArgumentNullException(nameof(textService));
    }

    /// <inheritdoc />
    public async ValueTask<DocumentComparisonResult> CompareDocumentsAsync(
        IPdfDocument documentA,
        IPdfDocument documentB,
        CancellationToken cancellationToken = default)
    {
        if (documentA == null) throw new ArgumentNullException(nameof(documentA));
        if (documentB == null) throw new ArgumentNullException(nameof(documentB));

        cancellationToken.ThrowIfCancellationRequested();

        var textDiffs = new List<TextDiffChunk>();
        var visualDiffPages = new List<int>();
        int maxPages = Math.Max(documentA.PageCount, documentB.PageCount);
        double totalSimilarity = 0.0;
        int comparedPages = 0;

        for (int p = 1; p <= maxPages; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string textA = p <= documentA.PageCount ? await _textService.ExtractPageTextAsync(documentA, p, cancellationToken) : string.Empty;
            string textB = p <= documentB.PageCount ? await _textService.ExtractPageTextAsync(documentB, p, cancellationToken) : string.Empty;

            if (textA != textB)
            {
                if (string.IsNullOrEmpty(textA))
                {
                    textDiffs.Add(new TextDiffChunk { Type = DiffType.Added, Text = textB, PageNumber = p });
                }
                else if (string.IsNullOrEmpty(textB))
                {
                    textDiffs.Add(new TextDiffChunk { Type = DiffType.Deleted, Text = textA, PageNumber = p });
                }
                else
                {
                    textDiffs.Add(new TextDiffChunk { Type = DiffType.Modified, Text = $"From: '{textA}'\nTo: '{textB}'", PageNumber = p });
                }
            }

            if (p <= documentA.PageCount && p <= documentB.PageCount)
            {
                var req = new RenderRequest { PageNumber = p, Dpi = 72.0 };
                using var pageA = await _renderer.RenderPageAsync(documentA, req, cancellationToken);
                using var pageB = await _renderer.RenderPageAsync(documentB, req, cancellationToken);

                double sim = ComputePixelSimilarity(pageA, pageB);
                totalSimilarity += sim;
                comparedPages++;
                if (sim < 0.999)
                {
                    visualDiffPages.Add(p);
                }
            }
            else
            {
                visualDiffPages.Add(p);
            }
        }

        // Average over the pages actually COMPARED, not over the longer document's page
        // count. Only common pages contribute to totalSimilarity, so dividing by maxPages
        // reported a 10-page document that matches the first 10 pages of a 100-page one as
        // 10% similar rather than "10 identical pages, 90 added".
        double avgSimilarity = comparedPages > 0 ? totalSimilarity / comparedPages : 1.0;

        return new DocumentComparisonResult
        {
            PageCountA = documentA.PageCount,
            PageCountB = documentB.PageCount,
            VisualSimilarityScore = avgSimilarity,
            TextDifferences = textDiffs,
            PagesWithVisualDifferences = visualDiffPages
        };
    }

    /// <summary>
    /// Word-level differences between two documents' text, with where each changed word is on
    /// its page. The whole document is compared at once, so text that moved across a page
    /// break is not a change.
    /// </summary>
    /// <param name="documentA">The older document.</param>
    /// <param name="documentB">The newer document.</param>
    /// <param name="ignoreCase">True treats words that differ only in case as the same.</param>
    /// <param name="cancellationToken">Cancels the comparison.</param>
    public async ValueTask<IReadOnlyList<TextChange>> CompareTextAsync(IPdfDocument documentA, IPdfDocument documentB,
        bool ignoreCase = false, CancellationToken cancellationToken = default)
    {
        async Task<List<CompareWord>> WordsOf(IPdfDocument doc)
        {
            var words = new List<CompareWord>();
            for (int p = 1; p <= doc.PageCount; p++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var s in await _textService.ExtractTextSegmentsAsync(doc, p, cancellationToken))
                    if (!string.IsNullOrWhiteSpace(s.Text))
                        words.AddRange(Tokens(s.Text.Trim(), p, s.X, s.Y, s.Width, s.Height));
            }
            return words;
        }
        var a = await WordsOf(documentA);
        var b = await WordsOf(documentB);
        return await Task.Run(() => TextComparer.Compare(a, b, ignoreCase), cancellationToken);
    }

    /// <summary>
    /// A word split into its letters-and-digits and its punctuation, each with its share of the
    /// word's box: "email." and "email" then match, and a comma added after a word is just the comma.
    /// </summary>
    internal static IEnumerable<CompareWord> Tokens(string text, int page, double x, double y, double w, double h)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(text, @"[\p{L}\p{N}\p{M}]+|[^\p{L}\p{N}\p{M}\s]+");
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            double x0 = x + w * m.Index / text.Length, width = w * m.Length / text.Length;
            yield return new CompareWord(m.Value, page, x0, y, width, h);
        }
    }

    /// <inheritdoc />
    public async ValueTask<RenderedPage> GenerateVisualDiffPageAsync(
        IPdfDocument documentA,
        IPdfDocument documentB,
        int pageNumber,
        double dpi = 150.0,
        CancellationToken cancellationToken = default)
    {
        if (documentA == null) throw new ArgumentNullException(nameof(documentA));
        if (documentB == null) throw new ArgumentNullException(nameof(documentB));

        cancellationToken.ThrowIfCancellationRequested();

        var req = new RenderRequest { PageNumber = pageNumber, Dpi = dpi };
        using var pageA = await _renderer.RenderPageAsync(documentA, req, cancellationToken);
        using var pageB = await _renderer.RenderPageAsync(documentB, req, cancellationToken);

        int width = Math.Min(pageA.WidthPixels, pageB.WidthPixels);
        int height = Math.Min(pageA.HeightPixels, pageB.HeightPixels);
        int stride = width * 4;
        int byteLength = stride * height;

        // A zero-size page would otherwise hit ManagedMemoryOwner's length <= 0 guard and
        // throw ArgumentOutOfRangeException out of a comparison API.
        if (byteLength <= 0)
        {
            return new RenderedPage(pageNumber, 0, 0, 0, dpi, PageRotation.Rotate0,
                new PixelBuffer(1));
        }

        var memoryOwner = new PixelBuffer(byteLength);
        try
        {
        var spanA = pageA.Pixels.Span;
        var spanB = pageB.Pixels.Span;
        var spanDiff = memoryOwner.Memory.Span;

        for (int y = 0; y < height; y++)
        {
            int rowStartA = y * pageA.Stride;
            int rowStartB = y * pageB.Stride;
            int rowStartDiff = y * stride;

            for (int x = 0; x < width; x++)
            {
                int idxA = rowStartA + (x * 4);
                int idxB = rowStartB + (x * 4);
                int idxDiff = rowStartDiff + (x * 4);

                byte bA = spanA[idxA], gA = spanA[idxA + 1], rA = spanA[idxA + 2];
                byte bB = spanB[idxB], gB = spanB[idxB + 1], rB = spanB[idxB + 2];

                int diff = Math.Abs(rA - rB) + Math.Abs(gA - gB) + Math.Abs(bA - bB);

                if (diff > 15)
                {
                    // Magenta highlight for visual difference
                    spanDiff[idxDiff] = 255;     // B
                    spanDiff[idxDiff + 1] = 0;   // G
                    spanDiff[idxDiff + 2] = 255; // R
                    spanDiff[idxDiff + 3] = 255; // A
                }
                else
                {
                    // Dimmed background
                    spanDiff[idxDiff] = (byte)(bA * 0.85);
                    spanDiff[idxDiff + 1] = (byte)(gA * 0.85);
                    spanDiff[idxDiff + 2] = (byte)(rA * 0.85);
                    spanDiff[idxDiff + 3] = 255;
                }
            }
        }

        return new RenderedPage(pageNumber, width, height, stride, dpi, PageRotation.Rotate0, memoryOwner);
        }
        catch
        {
            // memoryOwner is not owned by anything until the RenderedPage is constructed,
            // so any throw in the pixel loop above would otherwise leak it.
            memoryOwner.Dispose();
            throw;
        }
    }

    private static double ComputePixelSimilarity(RenderedPage a, RenderedPage b)
    {
        if (a.WidthPixels != b.WidthPixels || a.HeightPixels != b.HeightPixels) return 0.0;

        var spanA = a.Pixels.Span;
        var spanB = b.Pixels.Span;
        int count = Math.Min(spanA.Length, spanB.Length);
        if (count == 0) return 1.0;

        long matchingBytes = 0;
        for (int i = 0; i < count; i++)
        {
            if (Math.Abs(spanA[i] - spanB[i]) < 10) matchingBytes++;
        }

        return (double)matchingBytes / count;
    }

    /// <summary>The pixels of a difference picture, on the managed heap.</summary>
    private sealed class PixelBuffer(int length) : System.Buffers.IMemoryOwner<byte>
    {
        private byte[]? _buffer = new byte[length];

        public Memory<byte> Memory => _buffer is { } b ? b : throw new ObjectDisposedException(nameof(PixelBuffer));

        public void Dispose() => _buffer = null;
    }
}
