using System.Runtime.InteropServices;
using System.Windows;
using PdfViewer.Editing;

namespace PdfViewer.Services;

/// <summary>The system clipboard as plain text. A clipboard another program holds open is treated as empty (reading) or left as it is (writing).</summary>
public sealed class WpfTextClipboard : ITextClipboard
{
    public string? GetText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    public void SetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (COMException)
        {
            // Busy: the copy is lost, as in other programs when the clipboard cannot be opened.
        }
    }
}
