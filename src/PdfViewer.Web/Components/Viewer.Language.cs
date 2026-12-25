using System.Globalization;
using PdfViewer.Web.Interop;

namespace PdfViewer.Web.Components;

/// <summary>
/// The viewer's text in the language a host page asks for (locale in the options of PdfViewer.View).
/// The English text is the key: <c>T("Page {0} of {1}", n, count)</c> looks it up in
/// wwwroot/locale/{language}.json, which is read only for a language other than English, and gives
/// the English text when there is none. The demo's own page (welcome, help, status bar) is in English
/// only, and so are the messages of the API, which are for the developer of the host page.
/// tests/sdk/locale.test.mjs checks that every key used here is in every language.
/// </summary>
public sealed partial class Viewer
{
    /// <summary>The languages of wwwroot/locale.</summary>
    private static readonly string[] Languages = ["de", "es", "fr", "ja", "pt"];

    private string _language = "en";
    private Dictionary<string, string>? _translations;

    private string T(string english) => _translations != null && _translations.TryGetValue(english, out var text) ? text : english;

    private string T(string english, params object?[] values) => string.Format(CultureInfo.InvariantCulture, T(english), values);

    /// <summary>"1 page", "2 pages": <paramref name="one"/> and <paramref name="many"/> are keys, with the number as {0}.</summary>
    private string Count(int n, string one, string many) => T(n == 1 ? one : many, n);

    /// <summary>The locale the SDK puts in the frame's address, so that the wait for the document is in the reader's language too.</summary>
    private string LocaleOfUrl()
    {
        const string Name = "locale=";
        string? part = new Uri(Nav.Uri).Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith(Name, StringComparison.Ordinal));
        return part == null ? "en" : Uri.UnescapeDataString(part[Name.Length..]);
    }

    /// <summary>
    /// The viewer speaks <paramref name="locale"/> ("de", "de-AT", "pt_BR") from now on: English for a
    /// language it does not have, and when the language's file cannot be read.
    /// </summary>
    private async Task UseLocaleAsync(string locale)
    {
        string wanted = locale.Split('-', '_')[0].ToLowerInvariant();
        if (Array.IndexOf(Languages, wanted) < 0) wanted = "en";
        if (wanted == _language) return;
        Dictionary<string, string>? read = null;
        if (wanted != "en")
        {
            try
            {
                if (await CanvasInterop.ReadLocale(wanted) is { } json)
                    read = System.Text.Json.JsonSerializer.Deserialize(json, LocaleJson.Default.DictionaryStringString);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.JavaScript.JSException or System.Text.Json.JsonException)
            {
                // The viewer works in English.
            }
            if (read == null) wanted = "en";
        }
        _language = wanted;
        _translations = read;
        CanvasInterop.SetLanguage(wanted);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LocaleJson : System.Text.Json.Serialization.JsonSerializerContext;
