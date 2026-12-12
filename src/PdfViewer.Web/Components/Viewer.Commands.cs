using System.Text.Json;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Embed;
using PdfViewer.Web.Interop;

namespace PdfViewer.Web.Components;

/// <summary>
/// The embed SDK's viewer commands (0.8): undo and redo, print and download, the theme and night
/// pages, and the side panel. They do what the toolbar's buttons do, so a host page with its own
/// toolbar can hide the viewer's; the document's permissions apply as they do to the buttons.
/// </summary>
public sealed partial class Viewer
{
    /// <summary>The reply to a viewer command, or null when <paramref name="call"/> is another kind of call.</summary>
    private async Task<string?> AnswerCommandAsync(EmbedCall call, ViewerDocument doc)
    {
        int id = call.RequestId;
        switch (call.Method)
        {
            case EmbedMethod.Undo or EmbedMethod.Redo:
            {
                bool redo = call.Method == EmbedMethod.Redo;
                // What the toolbar's undo would undo: the text edits while text is edited, else the annotations.
                if (_textMode) await UndoTextAsync(redo);
                else if (redo) Redo();
                else Undo();
                return EmbedProtocol.Ok(id, WriteUndoState);
            }

            case EmbedMethod.Print:
            {
                if (!doc.CanPrint) return EmbedProtocol.Error(id, EmbedErrors.NotAllowed, "This document does not allow printing.");
                if (doc.PageCount > MaxPrintPages) return EmbedProtocol.Error(id, EmbedErrors.TooLarge, $"print: the document has more than {MaxPrintPages} pages, too many to print from the browser.");
                return await PrintCoreAsync() is { } failure ? CommandFailed(id, failure) : EmbedProtocol.Ok(id, null);
            }

            case EmbedMethod.Download:
                return await DownloadCoreAsync() is { } failed ? CommandFailed(id, failed) : EmbedProtocol.Ok(id, null);

            case EmbedMethod.SetTheme:
                _theme = call.Theme!;
                _config = _config with { Theme = _theme };
                CanvasInterop.SetTheme(_theme);
                return EmbedProtocol.Ok(id, null);

            case EmbedMethod.SetNightMode:
                if (_night != call.Enabled) ToggleNight();
                return EmbedProtocol.Ok(id, null);

            case EmbedMethod.OpenSidePanel:
            {
                if (!_config.HasSidePanel)
                    return EmbedProtocol.Error(id, EmbedErrors.NotAllowed, $"openSidePanel: the {EmbedConfig.ModeName(_config.Mode)} mode has no side panel.");
                Panel? panel = call.SidePanel switch
                {
                    "bookmarks" => _config.ShowBookmarks ? Panel.Outline : null,
                    "thumbnails" => _config.ShowThumbnails ? Panel.Thumbnails : null,
                    _ => _panel,
                };
                if (panel is not { } shown)
                {
                    string key = call.SidePanel == "bookmarks" ? "showBookmarks" : "showThumbnails";
                    return EmbedProtocol.Error(id, EmbedErrors.NotEnabled, $"openSidePanel: the config of previewFile has {key}: false.");
                }
                _panel = shown;
                if (!_sidebarOpen) _refit = true;
                _sidebarOpen = true;
                if (shown == Panel.Thumbnails) ShowThumbnails();
                return EmbedProtocol.Ok(id, null);
            }

            case EmbedMethod.CloseSidePanel:
                if (_sidebarOpen) _refit = true;
                _sidebarOpen = false;
                return EmbedProtocol.Ok(id, null);
        }
        return null;
    }

    private void WriteUndoState(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteBoolean("canUndo", _textMode ? CanUndoText : _session?.CanUndo == true);
        w.WriteBoolean("canRedo", _textMode ? CanRedoText : _session?.CanRedo == true);
        w.WriteEndObject();
    }

    /// <summary>print() or download() did not happen: a closed document is NO_DOCUMENT, anything else VIEWER_ERROR with the reason.</summary>
    private static string CommandFailed(int id, string failure) =>
        failure is NoDocument or DocumentClosed
            ? EmbedProtocol.Error(id, EmbedErrors.NoDocument, "No document is open, or another one replaced it.")
            : EmbedProtocol.Error(id, EmbedErrors.ViewerError, failure);
}
