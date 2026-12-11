using System.Text;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Oracle;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>
/// Writing document properties (the /Info dictionary and XMP) and the outline: read back by this
/// engine and by PDFium, in an incremental update and in a full rewrite.
/// </summary>
public class DocumentWriteTests
{
    private static async Task<PdfEditableDocument> Editable(byte[] bytes) => await PdfEditableDocument.OpenAsync(bytes);

    [Fact]
    public async Task Properties_NewInfo_ReadByPdfiumAndXmp()
    {
        // ThreePages has no /Info: one is added to the trailer.
        await using var doc = await Editable(NativeDocumentServicesTests.ThreePages());
        var when = new DateTimeOffset(2026, 12, 11, 10, 30, 0, TimeSpan.FromHours(5.5));
        doc.Apply(u => PdfDocumentInfo.WriteProperties(u, new PdfPropertyChanges
        {
            Title = "Čapek – R.U.R.",
            Author = "Ana",
            Subject = "Plays",
            Keywords = "robots, theatre",
            Creator = "Writer",
            Producer = "PdfEngine",
            CreationDate = when,
            ModDate = when,
            Custom = new Dictionary<string, string?> { ["Department"] = "Archive" },
        }));
        Assert.True(doc.IsModified);

        using var oracle = new PdfiumOracle(doc.Bytes);
        Assert.Equal("Čapek – R.U.R.", oracle.MetaText("Title"));
        Assert.Equal("Ana", oracle.MetaText("Author"));
        Assert.Equal("Plays", oracle.MetaText("Subject"));
        Assert.Equal("robots, theatre", oracle.MetaText("Keywords"));
        Assert.Equal("Writer", oracle.MetaText("Creator"));
        Assert.Equal("PdfEngine", oracle.MetaText("Producer"));
        Assert.Equal("D:20261211103000+05'30'", oracle.MetaText("ModDate"));
        Assert.Equal(3, oracle.PageCount);

        using var reopened = await PdfVectorDocument.OpenAsync(doc.Bytes);
        var p = PdfDocumentInfo.ReadProperties(reopened);
        Assert.Equal("Čapek – R.U.R.", p.Title);
        Assert.Equal("Archive", p.Custom["Department"]);

        var xmp = Encoding.UTF8.GetString(MetadataBytes(reopened));
        Assert.Contains("Čapek – R.U.R.", xmp);
        Assert.Contains("<pdf:Producer>PdfEngine</pdf:Producer>", xmp);
        Assert.Contains("2026-12-11T10:30:00+05:30", xmp);
    }

    [Fact]
    public async Task Properties_EmptyRemoves_NullKeeps_AndAFullRewriteKeepsThem()
    {
        await using var doc = await Editable(NativeDocumentServicesTests.ThreePages());
        doc.Apply(u => PdfDocumentInfo.WriteProperties(u, new PdfPropertyChanges { Title = "T", Author = "A" }));
        doc.Apply(u => PdfDocumentInfo.WriteProperties(u, new PdfPropertyChanges { Author = "", SetModDate = false }));

        using var reopened = await PdfVectorDocument.OpenAsync(doc.Bytes);
        var p = PdfDocumentInfo.ReadProperties(reopened);
        Assert.Equal("T", p.Title);
        Assert.Equal(string.Empty, p.Author);
        Assert.DoesNotContain("<rdf:li>A</rdf:li>", Encoding.UTF8.GetString(MetadataBytes(reopened)));

        var full = PdfFullWriter.Rewrite(reopened);
        using var rewritten = await PdfVectorDocument.OpenAsync(full);
        Assert.Equal("T", PdfDocumentInfo.ReadProperties(rewritten).Title);
    }

    [Fact]
    public async Task Properties_RefuseStandardKeysInCustom()
    {
        await using var doc = await Editable(NativeDocumentServicesTests.ThreePages());
        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfDocumentInfo.WriteProperties(u,
            new PdfPropertyChanges { Custom = new Dictionary<string, string?> { ["Title"] = "x" } })));
        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfDocumentInfo.WriteProperties(u,
            new PdfPropertyChanges { Custom = new Dictionary<string, string?> { ["Bad Key"] = "x" } })));
        Assert.False(doc.IsModified);
    }

    [Fact]
    public async Task Outline_RoundTrips_ThroughPdfium()
    {
        await using var doc = await Editable(NativeDocumentServicesTests.ThreePages());
        var outline = new[]
        {
            new PdfOutlineItem("Chapter 1", new PdfDestination(0, PdfDestinationFit.Fit, []), null,
            [
                new PdfOutlineItem("Section 1.1", new PdfDestination(1, PdfDestinationFit.XYZ, [null, 200, null]), null, []),
                new PdfOutlineItem("Website", null, new PdfAction(PdfActionKind.Uri, "URI") { Uri = "https://example.com/ä" }, []),
            ]) { Count = 2, Style = 2, Color = [1, 0, 0] },
            new PdfOutlineItem("Chapter 2", null, new PdfAction(PdfActionKind.GoTo, "GoTo") { Destination = new PdfDestination(2, PdfDestinationFit.FitH, [100]) }, []),
            new PdfOutlineItem("Last page", null, new PdfAction(PdfActionKind.Named, "Named") { Name = "LastPage" }, []),
        };
        doc.Apply(u => PdfDocumentInfo.WriteOutline(u, outline));

        using var oracle = new PdfiumOracle(doc.Bytes);
        var pdfium = oracle.Outline();
        Assert.Equal(new[] { "Chapter 1", "Section 1.1", "Website", "Chapter 2", "Last page" }, pdfium.Select(b => b.Title));
        Assert.Equal(new[] { 0, 1, 1, 0, 0 }, pdfium.Select(b => b.Depth));
        Assert.Equal(new[] { 0, 1, -1, 2, -1 }, pdfium.Select(b => b.PageIndex));

        using var reopened = await PdfVectorDocument.OpenAsync(doc.Bytes);
        var read = PdfDocumentInfo.ReadOutline(reopened);
        Assert.Equal(3, read.Count);
        Assert.True(read[0].IsOpen);
        Assert.Equal(2, read[0].Style);
        Assert.Equal(new double[] { 1, 0, 0 }, read[0].Color);
        Assert.Equal("https://example.com/%C3%A4", read[0].Children[1].Action?.Uri);
        Assert.Equal(PdfDestinationFit.XYZ, read[0].Children[0].Destination?.Fit);
        Assert.Equal(200, read[0].Children[0].Destination?.Parameters[1]);
        Assert.Equal("LastPage", read[2].Action?.Name);

        // Written back unchanged, and removed.
        doc.Apply(u => PdfDocumentInfo.WriteOutline(u, read));
        using (var again = await PdfVectorDocument.OpenAsync(doc.Bytes))
            Assert.Equal(read.Select(i => i.Title), PdfDocumentInfo.ReadOutline(again).Select(i => i.Title));
        doc.Apply(u => PdfDocumentInfo.WriteOutline(u, []));
        using (var removed = await PdfVectorDocument.OpenAsync(doc.Bytes))
            Assert.Empty(PdfDocumentInfo.ReadOutline(removed));
    }

    [Fact]
    public async Task Outline_RefusesScriptsAndPagesOutsideTheDocument()
    {
        await using var doc = await Editable(NativeDocumentServicesTests.ThreePages());
        Assert.Throws<NotSupportedException>(() => doc.Apply(u => PdfDocumentInfo.WriteOutline(u,
            [new PdfOutlineItem("x", null, new PdfAction(PdfActionKind.JavaScript, "JavaScript"), [])])));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Apply(u => PdfDocumentInfo.WriteOutline(u,
            [new PdfOutlineItem("x", new PdfDestination(3, PdfDestinationFit.Fit, []), null, [])])));
        Assert.False(doc.IsModified);
    }

    private static byte[] MetadataBytes(PdfVectorDocument doc)
    {
        var r = doc.Resolver;
        var stream = r.Resolve(doc.Catalog["Metadata"]) as Objects.PdfStream ?? throw new Xunit.Sdk.XunitException("No /Metadata stream.");
        return new Streams.PdfStreamDecoder(null, r.Resolve).DecodeStream(stream);
    }
}
