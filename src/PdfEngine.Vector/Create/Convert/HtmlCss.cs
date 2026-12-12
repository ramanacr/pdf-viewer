using System.Globalization;
using System.Text;

namespace PdfEngine.Vector.Create;

/// <summary>
/// The small part of CSS the HTML converter reads: declarations ("name: value; …"), colours,
/// lengths, and style sheets of rules whose selectors are a type, a class, a type with a class,
/// or an id. Other selectors and at-rules are skipped.
/// </summary>
internal sealed class HtmlCss
{
    private readonly List<Rule> _rules = [];

    private sealed record Rule(string? Tag, string? Class, string? Id, int Specificity, int Order, List<(string Name, string Value)> Declarations);

    public bool IsEmpty => _rules.Count == 0;

    /// <summary>Adds the rules of a style sheet.</summary>
    public void AddSheet(string css)
    {
        string text = StripComments(css);
        int i = 0, n = text.Length;
        while (i < n)
        {
            int open = text.IndexOf('{', i);
            if (open < 0) return;
            string prelude = text[i..open].Trim();
            int close = MatchingBrace(text, open);
            string body = text[(open + 1)..(close < 0 ? n : close)];
            i = close < 0 ? n : close + 1;
            if (prelude.StartsWith('@')) continue; // @media, @font-face, @page, …: skipped
            var declarations = Declarations(body);
            if (declarations.Count == 0) continue;
            foreach (string raw in prelude.Split(','))
            {
                if (ParseSelector(raw.Trim()) is { } selector)
                    _rules.Add(new Rule(selector.Tag, selector.Class, selector.Id, selector.Specificity, _rules.Count, declarations));
            }
        }
    }

    /// <summary>The declarations of the rules that match the element, the weakest first.</summary>
    public IEnumerable<(string Name, string Value)> Matching(HtmlNode element)
    {
        if (_rules.Count == 0) return [];
        string[] classes = (element.Attribute("class") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string? id = element.Attribute("id");
        return _rules
            .Where(r => (r.Tag == null || r.Tag == element.Name)
                        && (r.Class == null || classes.Contains(r.Class, StringComparer.Ordinal))
                        && (r.Id == null || r.Id == id))
            .OrderBy(r => r.Specificity).ThenBy(r => r.Order)
            .SelectMany(r => r.Declarations);
    }

    private static (string? Tag, string? Class, string? Id, int Specificity)? ParseSelector(string selector)
    {
        if (selector.Length == 0) return null;
        if (selector == "*") return (null, null, null, 0);
        if (selector[0] == '#')
            return IsIdent(selector[1..]) ? (null, null, selector[1..], 100) : null;
        int dot = selector.IndexOf('.');
        string tag = dot < 0 ? selector : selector[..dot];
        string? cls = dot < 0 ? null : selector[(dot + 1)..];
        if (tag.Length > 0 && !IsIdent(tag)) return null;
        if (cls != null && !IsIdent(cls)) return null;
        return (tag.Length > 0 ? tag.ToLowerInvariant() : null, cls, null, (tag.Length > 0 ? 1 : 0) + (cls != null ? 10 : 0));
    }

    private static bool IsIdent(string s) => s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static int MatchingBrace(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return i;
        }
        return -1;
    }

    private static string StripComments(string css)
    {
        if (!css.Contains("/*", StringComparison.Ordinal)) return css;
        var sb = new StringBuilder(css.Length);
        int i = 0;
        while (i < css.Length)
        {
            int start = css.IndexOf("/*", i, StringComparison.Ordinal);
            if (start < 0)
            {
                sb.Append(css, i, css.Length - i);
                break;
            }
            sb.Append(css, i, start - i);
            int end = css.IndexOf("*/", start + 2, StringComparison.Ordinal);
            i = end < 0 ? css.Length : end + 2;
        }
        return sb.ToString();
    }

    /// <summary>The declarations of a style attribute or rule body, names in lower case.</summary>
    public static List<(string Name, string Value)> Declarations(string body)
    {
        var list = new List<(string, string)>();
        foreach (string part in StripComments(body).Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            string name = part[..colon].Trim().ToLowerInvariant();
            string value = part[(colon + 1)..].Trim();
            if (value.EndsWith("!important", StringComparison.OrdinalIgnoreCase)) value = value[..^10].Trim();
            if (name.Length > 0 && value.Length > 0) list.Add((name, value));
        }
        return list;
    }

    private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "000000", ["white"] = "ffffff", ["red"] = "ff0000", ["green"] = "008000", ["blue"] = "0000ff",
        ["yellow"] = "ffff00", ["cyan"] = "00ffff", ["aqua"] = "00ffff", ["magenta"] = "ff00ff", ["fuchsia"] = "ff00ff",
        ["gray"] = "808080", ["grey"] = "808080", ["silver"] = "c0c0c0", ["maroon"] = "800000", ["olive"] = "808000",
        ["lime"] = "00ff00", ["navy"] = "000080", ["purple"] = "800080", ["teal"] = "008080", ["orange"] = "ffa500",
        ["brown"] = "a52a2a", ["pink"] = "ffc0cb", ["darkred"] = "8b0000", ["darkgreen"] = "006400", ["darkblue"] = "00008b",
        ["darkgray"] = "a9a9a9", ["darkgrey"] = "a9a9a9", ["lightgray"] = "d3d3d3", ["lightgrey"] = "d3d3d3", ["gold"] = "ffd700",
        ["indigo"] = "4b0082", ["violet"] = "ee82ee", ["crimson"] = "dc143c", ["steelblue"] = "4682b4", ["lightblue"] = "add8e6",
        ["lightyellow"] = "ffffe0", ["lightgreen"] = "90ee90", ["whitesmoke"] = "f5f5f5", ["dimgray"] = "696969", ["dimgrey"] = "696969",
    };

    /// <summary>A CSS colour: a name, #rgb, #rrggbb(aa), or rgb()/rgba(); null for anything else (or transparent).</summary>
    public static PdfFlowColor? Color(string value)
    {
        string v = value.Trim();
        if (v.StartsWith('#'))
        {
            string h = v[1..];
            if (h.Length == 8) h = h[..6];
            else if (h.Length == 4) h = h[..3];
            return PdfFlowColor.FromHex(h);
        }
        if (Named.TryGetValue(v, out string? hex)) return PdfFlowColor.FromHex(hex);
        if (v.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            int open = v.IndexOf('('), close = v.LastIndexOf(')');
            if (open < 0 || close < open) return null;
            string[] parts = v[(open + 1)..close].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return null;
            var c = new double[3];
            for (int k = 0; k < 3; k++)
            {
                string p = parts[k];
                bool percent = p.EndsWith('%');
                if (!double.TryParse(percent ? p[..^1] : p, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)) return null;
                c[k] = Math.Clamp(percent ? x / 100 : x / 255, 0, 1);
            }
            return new PdfFlowColor(c[0], c[1], c[2]);
        }
        return null;
    }

    /// <summary>A length in points; em and % are of <paramref name="relativeTo"/>, rem of <paramref name="root"/>; a bare number is pixels.</summary>
    public static double? Length(string value, double relativeTo, double root)
    {
        string v = value.Trim().ToLowerInvariant();
        int end = 0;
        while (end < v.Length && (char.IsAsciiDigit(v[end]) || v[end] is '.' or '-' or '+')) end++;
        if (end == 0 || !double.TryParse(v[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)) return null;
        string unit = v[end..].Trim();
        double? points = unit switch
        {
            "" or "px" => x * 0.75,
            "pt" => x,
            "pc" => x * 12,
            "in" => x * 72,
            "cm" => x * 72 / 2.54,
            "mm" => x * 72 / 25.4,
            "em" => x * relativeTo,
            "rem" => x * root,
            "%" => x * relativeTo / 100,
            _ => null,
        };
        return points is { } p && double.IsFinite(p) ? p : null;
    }

    /// <summary>A font size (a length or keyword) in points, given the parent's size.</summary>
    public static double? FontSize(string value, double parent, double root)
    {
        double? size = value.Trim().ToLowerInvariant() switch
        {
            "xx-small" => 7,
            "x-small" => 7.5,
            "small" => 10,
            "medium" => 12,
            "large" => 13.5,
            "x-large" => 18,
            "xx-large" => 24,
            "xxx-large" => 36,
            "smaller" => parent / 1.2,
            "larger" => parent * 1.2,
            var v => Length(v, parent, root),
        };
        return size is { } s ? Math.Clamp(s, 1, 400) : null;
    }

    /// <summary>The flow font family for a CSS font-family list: the first family, generic names and common faces mapped to the standard fonts.</summary>
    public static string? FontFamily(string value)
    {
        foreach (string raw in value.Split(','))
        {
            string f = raw.Trim().Trim('"', '\'').Trim();
            if (f.Length == 0) continue;
            return f.ToLowerInvariant() switch
            {
                "sans-serif" or "helvetica" or "arial" or "system-ui" or "ui-sans-serif" => "Helvetica",
                "serif" or "times" or "times new roman" or "times-roman" or "ui-serif" => "Times",
                "monospace" or "courier" or "courier new" or "ui-monospace" => "Courier",
                _ => f,
            };
        }
        return null;
    }
}
