using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace PdfViewer.Web.Interop;

/// <summary>
/// Synchronous calls into wwwroot/js/text-edit.js (Edit Text): what to draw for the paragraph being
/// edited, the engine's drawing of its area (a view of WebAssembly memory, not serialized), and the
/// hidden text field's focus and clipboard text.
/// </summary>
[SupportedOSPlatform("browser")]
internal static partial class TextEditInterop
{
    public const string ModuleName = "textedit";

    [JSImport("setTextMode", ModuleName)]
    public static partial void SetTextMode(bool on);

    [JSImport("setTextEdit", ModuleName)]
    public static partial void SetTextEdit(string? json);

    [JSImport("setTextSelection", ModuleName)]
    public static partial void SetTextSelection(string text);

    [JSImport("blurTextSink", ModuleName)]
    public static partial void BlurTextSink();

    [JSImport("focusTextSink", ModuleName)]
    public static partial void FocusTextSink();

    [JSImport("setTextLive", ModuleName)]
    public static partial void SetTextLive(int page, [JSMarshalAs<JSType.MemoryView>] ArraySegment<byte> bgra, int width, int height,
        double x, double y, double w, double h, int version);
}
