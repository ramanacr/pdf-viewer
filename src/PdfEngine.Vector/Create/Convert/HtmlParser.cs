using System.Net;
using System.Text;

namespace PdfEngine.Vector.Create;

/// <summary>An element or a piece of text of a parsed HTML document.</summary>
internal sealed class HtmlNode
{
    public HtmlNode(string name, Dictionary<string, string>? attributes = null)
    {
        Name = name;
        Attributes = attributes ?? new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The lower-case element name, or "#text".</summary>
    public string Name { get; }

    /// <summary>The decoded text of a text node, or the raw content of a script or style element.</summary>
    public string? Text { get; init; }

    public Dictionary<string, string> Attributes { get; }

    public List<HtmlNode> Children { get; } = [];

    public HtmlNode? Parent { get; set; }

    public bool IsText => Name == "#text";

    public string? Attribute(string name) => Attributes.TryGetValue(name, out var v) ? v : null;
}

/// <summary>
/// A tolerant HTML tokenizer and tree builder: it never fails on bad markup. It knows void and
/// raw-text elements, closes paragraphs, list items and table cells that are left open the way
/// browsers do, ignores close tags with no open element, and decodes character references.
/// Elements nested deeper than the depth limit are dropped (their content is kept in the parent).
/// </summary>
internal static class HtmlParser
{
    private static readonly HashSet<string> Void = new(StringComparer.Ordinal)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "basefont", "frame", "keygen",
    };

    private static readonly HashSet<string> RawText = new(StringComparer.Ordinal)
    {
        "script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes", "noscript", "plaintext",
    };

    /// <summary>Elements that close an open paragraph.</summary>
    private static readonly HashSet<string> ClosesParagraph = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "blockquote", "center", "details", "dir", "div", "dl", "fieldset", "figcaption", "figure", "footer", "form",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "menu", "nav", "ol", "p", "pre", "section", "summary", "table", "ul", "li", "dd", "dt",
    };

    private static readonly HashSet<string> Headings = new(StringComparer.Ordinal) { "h1", "h2", "h3", "h4", "h5", "h6" };

    public static HtmlNode Parse(string html, int maxDepth)
    {
        var root = new HtmlNode("#root");
        var stack = new List<HtmlNode> { root };
        HtmlNode Current() => stack[^1];
        var text = new StringBuilder();

        void FlushText()
        {
            if (text.Length == 0) return;
            var node = new HtmlNode("#text") { Text = WebUtility.HtmlDecode(text.ToString()), Parent = Current() };
            Current().Children.Add(node);
            text.Clear();
        }

        // Pops up to and including the nearest open element named in `names`, unless an element in `boundary` comes first.
        void CloseNearest(ICollection<string> names, ICollection<string> boundary)
        {
            for (int k = stack.Count - 1; k > 0; k--)
            {
                if (names.Contains(stack[k].Name))
                {
                    stack.RemoveRange(k, stack.Count - k);
                    return;
                }
                if (boundary.Contains(stack[k].Name)) return;
            }
        }

        int i = 0, n = html.Length;
        while (i < n)
        {
            char c = html[i];
            if (c != '<' || i + 1 >= n)
            {
                text.Append(c);
                i++;
                continue;
            }
            char next = html[i + 1];
            if (next == '!' && string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                FlushText();
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (next is '!' or '?')
            {
                FlushText();
                int end = html.IndexOf('>', i + 2);
                i = end < 0 ? n : end + 1;
                continue;
            }
            if (next == '/')
            {
                int nameStart = i + 2, j = nameStart;
                while (j < n && IsNameChar(html[j])) j++;
                if (j == nameStart)
                {
                    // "</" not followed by a name: a bogus comment up to '>'.
                    FlushText();
                    int bogus = html.IndexOf('>', i + 2);
                    i = bogus < 0 ? n : bogus + 1;
                    continue;
                }
                FlushText();
                string name = html[nameStart..j].ToLowerInvariant();
                int close = html.IndexOf('>', j);
                i = close < 0 ? n : close + 1;
                if (name == "br")
                {
                    Current().Children.Add(new HtmlNode("br") { Parent = Current() });
                    continue;
                }
                if (name is "html" or "body" or "head") continue;
                for (int k = stack.Count - 1; k > 0; k--)
                {
                    if (stack[k].Name == name)
                    {
                        stack.RemoveRange(k, stack.Count - k);
                        break;
                    }
                    // A close tag does not reach out of a table cell or a table it is not in.
                    if (stack[k].Name is "td" or "th" or "table" && name is not ("td" or "th" or "tr" or "table" or "thead" or "tbody" or "tfoot")) break;
                }
                continue;
            }
            if (!char.IsAsciiLetter(next))
            {
                text.Append(c);
                i++;
                continue;
            }

            FlushText();
            int s = i + 1, e = s;
            while (e < n && IsNameChar(html[e])) e++;
            string tag = html[s..e].ToLowerInvariant();
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool selfClosing = false;
            i = ReadAttributes(html, e, attributes, ref selfClosing);

            // Implied end tags.
            if (ClosesParagraph.Contains(tag)) CloseNearest(["p"], ["td", "th", "table", "caption", "li", "dd", "dt", "button", "ul", "ol"]);
            if (Headings.Contains(tag) && Headings.Contains(Current().Name)) stack.RemoveAt(stack.Count - 1);
            switch (tag)
            {
                case "li": CloseNearest(["li"], ["ul", "ol", "table", "td", "th"]); break;
                case "dt" or "dd": CloseNearest(["dt", "dd"], ["dl", "table", "td", "th"]); break;
                case "tr": CloseNearest(["tr"], ["table", "thead", "tbody", "tfoot"]); break;
                case "td" or "th": CloseNearest(["td", "th"], ["tr", "table"]); break;
                case "thead" or "tbody" or "tfoot": CloseNearest(["thead", "tbody", "tfoot"], ["table"]); break;
                case "option": CloseNearest(["option"], ["select"]); break;
            }
            // Structure markers only: their content goes where it is.
            if (tag is "html" or "body" or "head") continue;

            var element = new HtmlNode(tag, attributes) { Parent = Current() };
            if (RawText.Contains(tag) && !selfClosing)
            {
                int end = IndexOfCloseTag(html, i, tag);
                string raw = html[i..(end < 0 ? n : end)];
                element = new HtmlNode(tag, attributes) { Parent = Current(), Text = tag is "title" or "textarea" ? WebUtility.HtmlDecode(raw) : raw };
                Current().Children.Add(element);
                if (end < 0) i = n;
                else
                {
                    int gt = html.IndexOf('>', end);
                    i = gt < 0 ? n : gt + 1;
                }
                continue;
            }
            Current().Children.Add(element);
            if (Void.Contains(tag) || selfClosing) continue;
            if (stack.Count <= maxDepth) stack.Add(element);
        }
        FlushText();
        return root;
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or ':' or '_';

    private static int IndexOfCloseTag(string html, int from, string tag)
    {
        int i = from;
        while ((i = html.IndexOf("</", i, StringComparison.Ordinal)) >= 0)
        {
            if (string.Compare(html, i + 2, tag, 0, tag.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
                (i + 2 + tag.Length >= html.Length || !IsNameChar(html[i + 2 + tag.Length])))
                return i;
            i += 2;
        }
        return -1;
    }

    /// <summary>Reads attributes from <paramref name="i"/> to the end of the tag; returns the index after the '&gt;'.</summary>
    private static int ReadAttributes(string html, int i, Dictionary<string, string> attributes, ref bool selfClosing)
    {
        int n = html.Length;
        while (i < n)
        {
            while (i < n && (char.IsWhiteSpace(html[i]) || html[i] == '/'))
            {
                if (html[i] == '/' && i + 1 < n && html[i + 1] == '>') selfClosing = true;
                i++;
            }
            if (i >= n) return n;
            if (html[i] == '>') return i + 1;
            int ns = i;
            while (i < n && !char.IsWhiteSpace(html[i]) && html[i] is not ('=' or '>' or '/')) i++;
            if (i == ns)
            {
                i++;
                continue;
            }
            string name = html[ns..i];
            while (i < n && char.IsWhiteSpace(html[i])) i++;
            string value = "";
            if (i < n && html[i] == '=')
            {
                i++;
                while (i < n && char.IsWhiteSpace(html[i])) i++;
                if (i < n && html[i] is '"' or '\'')
                {
                    char q = html[i];
                    int end = html.IndexOf(q, i + 1);
                    if (end < 0) end = n;
                    value = html[(i + 1)..end];
                    i = Math.Min(n, end + 1);
                }
                else
                {
                    int vs = i;
                    while (i < n && !char.IsWhiteSpace(html[i]) && html[i] != '>') i++;
                    value = html[vs..i];
                }
            }
            attributes.TryAdd(name, WebUtility.HtmlDecode(value));
        }
        return n;
    }
}
