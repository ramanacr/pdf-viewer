using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PdfEngine.Vector.Annotations;
using PdfEngine.Vector.Document;
using PdfViewer.Models;
using PdfViewer.Services;

namespace PdfViewer.ViewModels;

/// <summary>What <see cref="MainViewModel.ImportCommentsFromAsync"/> did: comments added, and comments left out.</summary>
/// <param name="Imported">The comments added to the document (one undo step).</param>
/// <param name="Skipped">
/// The comments the file had that were not added: on a page this document does not have, of a
/// kind the viewer does not show, or too large or damaged to read (<see cref="PdfXfdfImport.Skipped"/>).
/// </param>
public sealed record CommentImportResult(int Imported, int Skipped);

/// <summary>
/// File → Import Comments: the comments of an XFDF file (from this app, Acrobat or another viewer)
/// added to the open document as one undo step. The file is read by the engine's XFDF reader
/// (no DTD, no resolver, bounded sizes); nothing touches the PDF until it is saved.
/// </summary>
public partial class MainViewModel
{
    [RelayCommand]
    public async Task ImportCommentsAsync()
    {
        if (!IsDocumentLoaded || !Permit(DocumentPermissions.CanAnnotate, "importing comments")) return;
        var picker = new OpenFileDialog
        {
            Filter = "XFDF comments (*.xfdf)|*.xfdf|All Files (*.*)|*.*",
            Title = "Import comments",
        };
        if (picker.ShowDialog() != true) return;
        await ImportCommentsFromAsync(picker.FileName);
    }

    /// <summary>
    /// The work of <see cref="ImportCommentsAsync"/> without the dialog (tests call this): reads
    /// the XFDF file, converts each comment for its page and adds them all as one undo step.
    /// Null when nothing was read (no document, annotations not allowed, or the file is not XFDF).
    /// The status message gives counts and the file name only, never a comment's text.
    /// </summary>
    public async Task<CommentImportResult?> ImportCommentsFromAsync(string path)
    {
        if (!IsDocumentLoaded || _docService.CurrentBytes is not { } bytes) return null;
        if (!Permit(DocumentPermissions.CanAnnotate, "importing comments")) return null;
        try
        {
            // The reader takes at most MaxCharacters; a larger file is refused before it is read in.
            if (new FileInfo(path).Length > 4L * PdfAnnotationXfdf.MaxCharacters)
                throw new FormatException($"The file is larger than the {PdfAnnotationXfdf.MaxCharacters / (1024 * 1024)} MB an XFDF file may have.");
            string xml = await File.ReadAllTextAsync(path);
            var report = PdfAnnotationXfdf.ImportWithReport(xml);

            // The crop box of each page, as NativeDocumentServices.Load converts the document's own comments.
            using var doc = await PdfVectorDocument.OpenAsync(bytes, _docService.CurrentFilePath,
                password: _docService.IsDecryptedCopy ? null : _openPassword);
            int skipped = report.Skipped;
            var read = new List<(PdfAnnotation Annotation, AnnotationModel Model)>();
            foreach (var a in report.Annotations)
            {
                if (a.PageNumber < 1 || a.PageNumber > doc.PageCount || a.PageNumber > Pages.Count)
                {
                    skipped++;
                    continue;
                }
                var crop = doc.PageTree.Pages[a.PageNumber - 1].CropBox;
                if (NativeDocumentServices.ToModel(a, crop, null) is { } model) read.Add((a, model));
                else skipped++;
            }
            LinkImportedReplies(read);

            var changes = read.Select((r, i) => new AnnotationChange(r.Model, null, AnnotationState.Of(r.Model), AllAnnotations.Count + i, -1)).ToList();
            RecordAnnotationChange(changes.Count == 1 ? "Import Comment" : "Import Comments", changes);

            string name = Path.GetFileName(path);
            StatusText = skipped > 0
                ? $"Imported {changes.Count} comment(s) from {name}; {skipped} skipped (another page, an unsupported kind, or unreadable)."
                : $"Imported {changes.Count} comment(s) from {name}.";
            return new CommentImportResult(changes.Count, skipped);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StatusText = $"Comment import failed: {ex.Message}";
            ShowAlert($"The comments were not imported:\n\n{ex.Message}", "Import Comments", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    /// <summary>
    /// Replies in the file (an inreplyto naming another comment of the file by its name, on the
    /// same page) become replies to that comment here, with their review status, as
    /// NativeDocumentServices links the document's own threads. A reply whose chain does not reach
    /// a comment of the file that is no reply (a missing parent, a loop, or deeper than
    /// <see cref="PdfAnnotationLimits.MaxReplyDepth"/>) stays a note of its own.
    /// </summary>
    private static void LinkImportedReplies(IReadOnlyList<(PdfAnnotation Annotation, AnnotationModel Model)> read)
    {
        var byName = new Dictionary<string, (PdfAnnotation Annotation, AnnotationModel Model)>(StringComparer.Ordinal);
        foreach (var r in read)
            if (!string.IsNullOrEmpty(r.Annotation.Name)) byName.TryAdd(r.Annotation.Name, r);

        bool ReachesRoot(PdfAnnotation a)
        {
            var current = a;
            for (int depth = 0; depth <= PdfAnnotationLimits.MaxReplyDepth; depth++)
            {
                if (string.IsNullOrEmpty(current.InReplyToName)) return true;
                if (!byName.TryGetValue(current.InReplyToName, out var up) || ReferenceEquals(up.Annotation, a)) return false;
                current = up.Annotation;
            }
            return false;
        }

        foreach (var (a, m) in read)
        {
            if (m.Type != AnnotationType.Note || string.IsNullOrEmpty(a.InReplyToName)
                || !byName.TryGetValue(a.InReplyToName, out var parent) || ReferenceEquals(parent.Model, m)
                || parent.Annotation.PageNumber != a.PageNumber || !ReachesRoot(a)) continue;
            m.InReplyToId = parent.Model.Id;
            m.State = a.State;
            m.StateModel = a.StateModel;
            if (string.IsNullOrEmpty(a.Subject)) m.Title = string.Empty;
        }
    }
}
