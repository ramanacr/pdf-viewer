using PdfEngine.Rendering;
using PdfEngine.Vector.Direct2D;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Oracle;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>Layers (optional content): reading them and the panel order, showing and hiding on screen, and writing new ones.</summary>
public class LayerTests
{
    /// <summary>Three layers: A (red square, shown), B (green square, hidden), C (locked), with a nested panel and a label.</summary>
    private static byte[] Layered()
    {
        var b = new VectorPdfBuilder();
        int a = b.Add("<< /Type /OCG /Name (Red) >>");
        int g = b.Add("<< /Type /OCG /Name (Green) /Intent [/View /Design] >>");
        int c = b.Add("<< /Type /OCG /Name (Notes) >>");
        b.AddPage("/OC /A BDC 1 0 0 rg 20 20 60 60 re f EMC /OC /G BDC 0 1 0 rg 120 20 60 60 re f EMC",
            $"<< /Properties << /A {a} 0 R /G {g} 0 R /C {c} 0 R >> >>");
        b.WithCatalog($"/OCProperties << /OCGs [{a} 0 R {g} 0 R {c} 0 R] /D << /OFF [{g} 0 R] /Locked [{c} 0 R] /Order [{a} 0 R [{g} 0 R] [(Extras) {c} 0 R]] >> >>");
        return b.Build();
    }

    private static async Task<RenderedPage> Render(PdfVectorDocument doc)
    {
        using var renderer = new Direct2DVectorRenderer();
        return await renderer.RenderDisplayListAsync(await doc.GetPageDisplayListAsync(1), new RenderRequest { PageNumber = 1, Dpi = 72 });
    }

    /// <summary>The colour at (x, y) in points on a 200-point-high page.</summary>
    private static (int R, int G, int B) At(RenderedPage page, double x, double y)
    {
        var span = page.Pixels.Span;
        int i = (int)(200 - y) * page.Stride + (int)x * 4;
        return (span[i + 2], span[i + 1], span[i]);
    }

    [Fact]
    public async Task Read_LayersAndPanel()
    {
        using var doc = await PdfVectorDocument.OpenAsync(Layered());
        var set = PdfLayers.Read(doc);
        Assert.Equal(new[] { "Red", "Green", "Notes" }, set.Layers.Select(l => l.Name));
        Assert.Equal(new[] { true, false, true }, set.Layers.Select(l => l.VisibleByDefault));
        Assert.Equal(new[] { true, false, true }, set.Layers.Select(l => l.IsVisible));
        Assert.Equal(new[] { false, false, true }, set.Layers.Select(l => l.Locked));
        Assert.Equal(new[] { "View", "Design" }, set.Layers[1].Intent);

        Assert.Equal(2, set.Panel.Count);
        Assert.Equal("Red", set.Panel[0].Layer?.Name);
        Assert.Equal("Green", Assert.Single(set.Panel[0].Children).Layer?.Name);
        Assert.Equal("Extras", set.Panel[1].Label);
        Assert.Equal("Notes", Assert.Single(set.Panel[1].Children).Layer?.Name);

        using var plain = await PdfVectorDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        Assert.Empty(PdfLayers.Read(plain).Layers);
    }

    [Fact]
    public async Task SetLayerVisible_ChangesWhatIsDrawn_NotTheFile()
    {
        using var doc = await PdfVectorDocument.OpenAsync(Layered());
        var layers = PdfLayers.Read(doc).Layers;
        int red = layers[0].ObjectNumber, green = layers[1].ObjectNumber;

        using (var page = await Render(doc))
        {
            Assert.Equal((255, 0, 0), At(page, 50, 50));
            Assert.Equal((255, 255, 255), At(page, 150, 50));
        }

        Assert.True(doc.SetLayerVisible(red, false));
        Assert.True(doc.SetLayerVisible(green, true));
        Assert.False(doc.SetLayerVisible(green, true)); // already shown
        Assert.False(doc.SetLayerVisible(1_000, true)); // no such layer
        Assert.False(doc.IsLayerVisible(red));
        using (var page = await Render(doc))
        {
            Assert.Equal((255, 255, 255), At(page, 50, 50));
            Assert.Equal((0, 255, 0), At(page, 150, 50));
        }
        Assert.False(PdfLayers.Read(doc).Layers[0].IsVisible);
        Assert.True(PdfLayers.Read(doc).Layers[0].VisibleByDefault);

        doc.ResetLayerVisibility();
        using (var page = await Render(doc))
            Assert.Equal((255, 0, 0), At(page, 50, 50));
    }

    [Fact]
    public async Task Add_Content_Rename_AndDefaultVisibility_ReadByPdfium()
    {
        await using var doc = await PdfEditableDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        int layer = 0;
        doc.Apply(u =>
        {
            layer = PdfLayers.Add(u, "Review marks", visibleByDefault: false);
            PdfLayers.AddContent(u, 1, layer, "0 0 1 rg 200 300 50 50 re f");
        });

        using (var reopened = await PdfVectorDocument.OpenAsync(doc.Bytes))
        {
            var added = Assert.Single(PdfLayers.Read(reopened).Layers);
            Assert.Equal("Review marks", added.Name);
            Assert.False(added.VisibleByDefault);
            Assert.Equal(added.ObjectNumber, Assert.Single(PdfLayers.Read(reopened).Panel).Layer?.ObjectNumber);
        }
        using (var oracle = new PdfiumOracle(doc.Bytes))
            Assert.True(Blue(oracle.Render(0)) == 0, "PDFium hides content in a layer that is off by default");

        doc.Apply(u =>
        {
            PdfLayers.SetDefaultVisibility(u, layer, true);
            PdfLayers.Rename(u, layer, "Approved");
        });
        using (var oracle = new PdfiumOracle(doc.Bytes))
            Assert.True(Blue(oracle.Render(0)) > 1000, "PDFium shows the layer once it is on by default");
        using (var reopened = await PdfVectorDocument.OpenAsync(doc.Bytes))
        {
            var renamed = Assert.Single(PdfLayers.Read(reopened).Layers);
            Assert.Equal("Approved", renamed.Name);
            Assert.True(renamed.VisibleByDefault);
            // The page's own content is still drawn.
            Assert.Equal(3, reopened.PageCount);
        }

        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfLayers.Rename(u, 1, "Not a layer")));
    }

    [Fact]
    public async Task SetDefaultVisibility_WithBaseStateOff()
    {
        var b = new VectorPdfBuilder();
        int a = b.Add("<< /Type /OCG /Name (A) >>");
        b.AddPage("/OC /A BDC 1 0 0 rg 20 20 60 60 re f EMC", $"<< /Properties << /A {a} 0 R >> >>");
        b.WithCatalog($"/OCProperties << /OCGs [{a} 0 R] /D << /BaseState /OFF >> >>");
        await using var doc = await PdfEditableDocument.OpenAsync(b.Build());
        using (var before = await PdfVectorDocument.OpenAsync(doc.Bytes))
            Assert.False(PdfLayers.Read(before).Layers[0].VisibleByDefault);
        doc.Apply(u => PdfLayers.SetDefaultVisibility(u, a, true));
        using var after = await PdfVectorDocument.OpenAsync(doc.Bytes);
        Assert.True(PdfLayers.Read(after).Layers[0].VisibleByDefault);
        using var page = await Render(after);
        Assert.Equal((255, 0, 0), At(page, 50, 50));
    }

    private static int Blue((int Width, int Height, byte[] Bgra) page)
    {
        int count = 0;
        for (int i = 0; i < page.Bgra.Length; i += 4)
            if (page.Bgra[i] > 200 && page.Bgra[i + 1] < 50 && page.Bgra[i + 2] < 50) count++;
        return count;
    }
}
