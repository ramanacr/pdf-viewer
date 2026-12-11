using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using PdfEngine.Vector.Objects;

namespace PdfEngine.Vector.PdfA;

/// <summary>
/// Level A (accessible): the document is tagged (PDF/A-1 6.8, PDF/A-2 and -3 6.7). Marked content,
/// a structure tree, structure types that are standard or mapped to a standard type, and language
/// tags that are well formed.
/// </summary>
internal sealed partial class PdfAChecker
{
    /// <summary>The standard structure types of PDF 1.4 (9.7.4), which PDF/A-1 refers to.</summary>
    private static readonly HashSet<string> StandardTypes14 = new(StringComparer.Ordinal)
    {
        "Document", "Part", "Art", "Sect", "Div", "BlockQuote", "Caption", "TOC", "TOCI", "Index", "NonStruct", "Private",
        "P", "H", "H1", "H2", "H3", "H4", "H5", "H6", "L", "LI", "Lbl", "LBody", "Table", "TR", "TH", "TD",
        "Span", "Quote", "Note", "Reference", "BibEntry", "Code", "Link", "Figure", "Formula", "Form",
    };

    /// <summary>The standard structure types of ISO 32000-1 (14.8.4), which PDF/A-2 and -3 refer to.</summary>
    private static readonly HashSet<string> StandardTypes17 = new(StandardTypes14, StringComparer.Ordinal)
    {
        "THead", "TBody", "TFoot", "Annot", "Ruby", "RB", "RT", "RP", "Warichu", "WT", "WP",
    };

    // PDF/A-1 takes RFC 1766 tags (letters only); PDF/A-2 and -3 RFC 3066 (digits after the first subtag).
    private static readonly Regex LangPart1 = new("^[a-zA-Z]{1,8}(-[a-zA-Z]{1,8})*$", RegexOptions.CultureInvariant);
    private static readonly Regex LangPart2 = new("^[a-zA-Z]{1,8}(-[a-zA-Z0-9]{1,8})*$", RegexOptions.CultureInvariant);

    private const int MaxStructureDepth = 256;

    private void CheckLogicalStructure()
    {
        if (Catalog == null) return;
        if (_r.Resolve(Catalog["MarkInfo"]) is not PdfDictionary markInfo || _r.Resolve(markInfo["Marked"]) is not PdfBoolean { Value: true })
            Fail("6.8.2.2", "6.7.2.2", 1, "The catalog has no /MarkInfo with /Marked true: the document is not marked as tagged.");
        CheckLang(Catalog["Lang"], "the catalog");

        if (_r.Resolve(Catalog["StructTreeRoot"]) is not PdfDictionary root)
        {
            Fail("6.8.3.3", "6.7.3.3", 1, "The catalog has no /StructTreeRoot: the document has no logical structure.");
            return;
        }

        var standard = _part == 1 ? StandardTypes14 : StandardTypes17;
        var roleMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_r.Resolve(root["RoleMap"]) is PdfDictionary map)
        {
            foreach (var (from, to) in map.Entries)
            {
                if (_r.Resolve(to) is not PdfName target) continue;
                roleMap[from] = target.Value;
                if (_part != 1 && standard.Contains(from))
                    Fail(null, "6.7.3.4", 3, $"The role map maps the standard type {from} to {target.Value}; standard types shall not be remapped.");
            }
        }

        var reported = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject Node, int Depth)>();
        stack.Push((root["K"] ?? PdfNull.Instance, 0));
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            if (depth > MaxStructureDepth) continue;
            switch (_r.Resolve(node))
            {
                case PdfArray kids:
                    for (int i = kids.Count - 1; i >= 0; i--) stack.Push((kids[i], depth));
                    break;
                case PdfDictionary element when visited.Add(element):
                    if (_r.Resolve(element["Type"]) is PdfName { Value: "MCR" or "OBJR" }) break;
                    if (_r.Resolve(element["S"]) is PdfName type && !standard.Contains(type.Value) && reported.Add(type.Value))
                        CheckMapping(type.Value, roleMap, standard);
                    CheckLang(element["Lang"], $"a structure element ({(_r.Resolve(element["S"]) as PdfName)?.Value ?? "no type"})");
                    if (element["K"] is { } k) stack.Push((k, depth + 1));
                    break;
            }
        }
    }

    /// <summary>A non-standard type maps, through the role map, to a standard type (6.8.3.4, 6.7.3.4).</summary>
    private void CheckMapping(string type, Dictionary<string, string> roleMap, HashSet<string> standard)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { type };
        string current = type;
        while (roleMap.TryGetValue(current, out var next))
        {
            if (standard.Contains(next)) return;
            if (!seen.Add(next))
            {
                Fail("6.8.3.4", "6.7.3.4", 2, $"The structure type {type} has a circular mapping in the role map.");
                return;
            }
            current = next;
        }
        Fail("6.8.3.4", "6.7.3.4", 1, $"The structure type {type} is not standard and the role map does not map it to a standard type.");
    }

    /// <summary>A /Lang value, when present and not empty, is a well-formed language tag (6.8.4, 6.7.4).</summary>
    private void CheckLang(PdfObject? value, string where)
    {
        if (_r.Resolve(value) is not PdfString lang) return;
        string text = lang.AsDecodedString();
        if (text.Length == 0 || (_part == 1 ? LangPart1 : LangPart2).IsMatch(text)) return;
        Fail("6.8.4", "6.7.4", 1, $"The /Lang of {where} is not a valid language tag: '{text}'.");
    }
}
