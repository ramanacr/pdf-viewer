using PdfEngine.Comparison;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Text;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Skia.Tests;

/// <summary>The comparison service with the packages alone: the Skia renderer and the vector text service.</summary>
public class ComparisonTests
{
    private const string Font = "<< /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >>";

    private static byte[] Pdf(params string[] lines)
    {
        var b = new VectorPdfBuilder();
        var content = string.Join(" ", lines.Select((l, i) => $"BT /F1 14 Tf 20 {170 - i * 20} Td ({l}) Tj ET"));
        b.AddPage(content, Font);
        return b.Build();
    }

    [Fact]
    public async Task Words_AndPixels_WithThePackagesOnly()
    {
        using var older = await PdfVectorDocument.OpenAsync(Pdf("The quick brown fox", "jumps over the dog"));
        using var newer = await PdfVectorDocument.OpenAsync(Pdf("The quick red fox", "jumps over the lazy dog"));
        using var renderer = new SkiaPdfRenderer();
        var service = new PdfComparisonService(renderer, new PdfVectorTextService());

        var changes = await service.CompareTextAsync(older, newer);
        Assert.Equal(2, changes.Count);
        Assert.Equal(ChangeKind.Replaced, changes[0].Kind);
        Assert.Equal("brown", changes[0].OldText);
        Assert.Equal("red", changes[0].NewText);
        Assert.Equal(ChangeKind.Inserted, changes[1].Kind);
        Assert.Equal("lazy", changes[1].NewText);
        Assert.Equal(1, changes[1].NewPage);

        var result = await service.CompareDocumentsAsync(older, newer);
        Assert.Equal(new[] { 1 }, result.PagesWithVisualDifferences);
        Assert.True(result.VisualSimilarityScore is > 0.5 and < 0.999);

        using var diff = await service.GenerateVisualDiffPageAsync(older, newer, 1, dpi: 72);
        var px = diff.Pixels.Span;
        int magenta = 0;
        for (int i = 0; i + 3 < px.Length; i += 4)
            if (px[i] == 255 && px[i + 1] == 0 && px[i + 2] == 255) magenta++;
        Assert.True(magenta > 20, $"expected marked pixels, got {magenta}");

        var same = await service.CompareTextAsync(older, older);
        Assert.Empty(same);
    }
}
