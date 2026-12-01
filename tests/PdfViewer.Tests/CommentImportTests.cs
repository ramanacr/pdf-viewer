using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PdfEngine.Vector;
using PdfEngine.Vector.Tests.Fixtures;
using PdfViewer.Core.Security;
using PdfViewer.Models;
using PdfViewer.Services;
using PdfViewer.ViewModels;
using Xunit;

namespace PdfViewer.Tests;

/// <summary>
/// Tools → Import Comments (#140): the comments of an XFDF file are added to the open document as
/// one undo step, on their pages, with the counts (never the text) in the status message.
/// </summary>
public class CommentImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "CommentImport_" + Guid.NewGuid().ToString("N"));

    public CommentImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    private async Task<MainViewModel> Open(string path)
    {
        var vm = new MainViewModel { ShowMessageBoxAction = (_, _, _, _) => { } };
        await vm.LoadDocumentAsync(path);
        Assert.True(vm.IsDocumentLoaded, vm.StatusText);
        return vm;
    }

    private static string Rgb(string? hex) => (hex ?? "").TrimStart('#').ToUpperInvariant() is { Length: >= 6 } h ? h[^6..] : "";

    private static AnnotationModel Comment(AnnotationType type, int page, string color, string contents) => new()
    {
        PageNumber = page,
        Type = type,
        X = 0.15, Y = 0.25, Width = 0.4, Height = 0.05,
        ColorHex = color,
        Contents = contents,
        Author = "Reviewer",
    };

    private async Task<string> ExportXfdf(string pdf, MainViewModel vm)
    {
        string xfdf = P($"comments_{Guid.NewGuid():N}.xfdf");
        using var service = new HybridVectorDocumentService(PdfSecurityPolicy.DefaultStrict, PdfEngineMode.Auto);
        await service.OpenDocumentAsync(pdf);
        await service.SaveAnnotatedDocumentAsync(xfdf, AnnotationSaveMode.ExportXfdf, vm.AllAnnotations.ToList(), pdf);
        Assert.True(File.Exists(xfdf));
        return xfdf;
    }

    [Fact]
    public async Task ExportedComments_ImportIntoACleanCopy_WithTheirTypePageColourAndText()
    {
        string pdf = TestPdfBuilder.CreateSimplePdf(P("source.pdf"), 3, "ImportToken");
        string xfdf;
        using (var source = await Open(pdf))
        {
            source.AddAnnotation(Comment(AnnotationType.Highlight, 1, "#FFD400", "First comment"));
            source.AddAnnotation(Comment(AnnotationType.Note, 2, "#2563EB", "Second comment"));
            source.AddAnnotation(Comment(AnnotationType.Rectangle, 3, "#E5484D", "Third comment"));
            xfdf = await ExportXfdf(pdf, source);
        }

        using var vm = await Open(pdf);   // the file on disk has no comments: they were only exported
        Assert.Empty(vm.AllAnnotations);
        var result = await vm.ImportCommentsFromAsync(xfdf);

        Assert.NotNull(result);
        Assert.Equal(3, result!.Imported);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(3, vm.AllAnnotations.Count);
        Assert.True(vm.HasUnsavedChanges);
        var byText = vm.AllAnnotations.ToDictionary(a => a.Contents);
        Assert.Equal((AnnotationType.Highlight, 1, "FFD400"), (byText["First comment"].Type, byText["First comment"].PageNumber, Rgb(byText["First comment"].ColorHex)));
        Assert.Equal((AnnotationType.Note, 2, "2563EB"), (byText["Second comment"].Type, byText["Second comment"].PageNumber, Rgb(byText["Second comment"].ColorHex)));
        Assert.Equal((AnnotationType.Rectangle, 3, "E5484D"), (byText["Third comment"].Type, byText["Third comment"].PageNumber, Rgb(byText["Third comment"].ColorHex)));
        // Each comment is on its page, as the document's own comments are.
        for (int p = 1; p <= 3; p++) Assert.Single(vm.Pages[p - 1].AnnotationsOnPage);
        // The message has counts and the file name, never a comment's text.
        Assert.Contains("Imported 3 comment(s)", vm.StatusText);
        Assert.DoesNotContain("comment\"", vm.StatusText);
        Assert.DoesNotContain("First comment", vm.StatusText);
    }

    [Fact]
    public async Task OneUndo_RemovesEveryImportedComment()
    {
        string pdf = TestPdfBuilder.CreateSimplePdf(P("undo.pdf"), 2, "UndoToken");
        string xfdf;
        using (var source = await Open(pdf))
        {
            source.AddAnnotation(Comment(AnnotationType.Highlight, 1, "#FFD400", "One"));
            source.AddAnnotation(Comment(AnnotationType.Underline, 1, "#22A06B", "Two"));
            source.AddAnnotation(Comment(AnnotationType.Note, 2, "#000000", "Three"));
            xfdf = await ExportXfdf(pdf, source);
        }

        using var vm = await Open(pdf);
        var existing = Comment(AnnotationType.Highlight, 2, "#FFD400", "Already here");
        vm.AddAnnotation(existing);
        Assert.Equal(3, (await vm.ImportCommentsFromAsync(xfdf))!.Imported);
        Assert.Equal(4, vm.AllAnnotations.Count);

        await vm.UndoAsync();
        Assert.Equal(new[] { existing }, vm.AllAnnotations.ToArray());
        Assert.Empty(vm.Pages[0].AnnotationsOnPage);
        Assert.Equal(new[] { existing }, vm.Pages[1].AnnotationsOnPage.ToArray());

        await vm.RedoAsync();
        Assert.Equal(4, vm.AllAnnotations.Count);
    }

    [Fact]
    public async Task AComment_OnAPagePastTheEnd_IsSkipped()
    {
        string pdf = TestPdfBuilder.CreateSimplePdf(P("short.pdf"), 2, "ShortToken");
        string xfdf = P("pages.xfdf");
        await File.WriteAllTextAsync(xfdf, """
            <?xml version="1.0" encoding="UTF-8"?>
            <xfdf xmlns="http://ns.adobe.com/xfdf/" xml:space="preserve">
              <annots>
                <text page="0" rect="100,600,120,620" color="#FFD400" name="in-range"><contents>On page one</contents></text>
                <text page="8" rect="100,600,120,620" color="#FFD400" name="past-end"><contents>On page nine</contents></text>
              </annots>
            </xfdf>
            """);

        using var vm = await Open(pdf);
        var result = await vm.ImportCommentsFromAsync(xfdf);

        Assert.Equal(new CommentImportResult(1, 1), result);
        var only = Assert.Single(vm.AllAnnotations);
        Assert.Equal(1, only.PageNumber);
        Assert.Contains("1 skipped", vm.StatusText);
        Assert.DoesNotContain("page nine", vm.StatusText);
    }

    [Fact]
    public async Task AReplyInTheFile_BecomesAReplyToItsComment()
    {
        string pdf = TestPdfBuilder.CreateSimplePdf(P("thread.pdf"), 1, "ThreadToken");
        string xfdf = P("thread.xfdf");
        await File.WriteAllTextAsync(xfdf, """
            <?xml version="1.0" encoding="UTF-8"?>
            <xfdf xmlns="http://ns.adobe.com/xfdf/" xml:space="preserve">
              <annots>
                <text page="0" rect="100,600,120,620" name="parent" title="Ana"><contents>Please check</contents></text>
                <text page="0" rect="100,600,120,620" name="reply" inreplyto="parent" title="Ben"><contents>Checked</contents></text>
                <text page="0" rect="100,600,120,620" name="loop-a" inreplyto="loop-b"><contents>A</contents></text>
                <text page="0" rect="100,600,120,620" name="loop-b" inreplyto="loop-a"><contents>B</contents></text>
              </annots>
            </xfdf>
            """);

        using var vm = await Open(pdf);
        Assert.Equal(4, (await vm.ImportCommentsFromAsync(xfdf))!.Imported);
        var parent = vm.AllAnnotations.Single(a => a.Contents == "Please check");
        var reply = vm.AllAnnotations.Single(a => a.Contents == "Checked");
        Assert.Equal(parent.Id, reply.InReplyToId);
        Assert.False(parent.IsReply);
        // Replies that only reach each other are kept as notes of their own.
        Assert.All(vm.AllAnnotations.Where(a => a.Contents is "A" or "B"), a => Assert.False(a.IsReply));
    }

    [Fact]
    public async Task AFileThatIsNotXfdf_ImportsNothing()
    {
        string pdf = TestPdfBuilder.CreateSimplePdf(P("plain.pdf"), 1, "PlainToken");
        string bad = P("not.xfdf");
        await File.WriteAllTextAsync(bad, "<html><body>not xfdf</body></html>");

        using var vm = await Open(pdf);
        Assert.Null(await vm.ImportCommentsFromAsync(bad));
        Assert.Empty(vm.AllAnnotations);
        Assert.False(vm.CanUndo);
    }
}
