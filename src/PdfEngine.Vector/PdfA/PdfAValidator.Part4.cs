using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Parsing;
using PdfEngine.Vector.PdfA.Xmp;

namespace PdfEngine.Vector.PdfA;

/// <summary>
/// PDF/A-4 (ISO 19005-4:2020). Most of its rules restate a PDF/A-2 rule for PDF 2.0 under a new
/// number: the shared checks report them through <see cref="Part4Rules"/>. A PDF/A-2 rule PDF/A-4
/// dropped (the implementation limits, CharSet and CIDSet, the XMP extension schemas and others) has
/// no entry and is not reported. The rules PDF/A-4 adds or changes are checked here.
/// </summary>
internal sealed partial class PdfAChecker
{
    /// <summary>The PDF/A-2 rule (as this checker numbers it) to the PDF/A-4 rule with the same requirement (veraPDF numbering).</summary>
    private static readonly Dictionary<string, (string Clause, int Test)> Part4Rules = new(StringComparer.Ordinal)
    {
        ["6.1-0"] = ("6.1", 0),
        // File structure.
        ["6.1.2-1"] = ("6.1.2", 1), ["6.1.2-2"] = ("6.1.2", 2),
        ["6.1.3-1"] = ("6.1.3", 1), ["6.1.3-2"] = ("6.1.3", 2), ["6.1.3-3"] = ("6.1.3", 3),
        ["6.1.4-1"] = ("6.1.4", 1), ["6.1.4-2"] = ("6.1.4", 1),
        ["6.1.6-1"] = ("6.1.5", 1), ["6.1.6-2"] = ("6.1.5", 2),
        ["6.1.7.1-1"] = ("6.1.6.1", 1), ["6.1.7.1-2"] = ("6.1.6.1", 1), ["6.1.7.1-3"] = ("6.1.6.1", 2),
        ["6.1.7.2-1"] = ("6.1.6.2", 1), ["6.1.7.2-2"] = ("6.1.6.2", 1),
        ["6.1.8-1"] = ("6.1.7", 1),
        ["6.1.9-1"] = ("6.1.8", 1), ["6.1.9-2"] = ("6.1.8", 1), ["6.1.9-3"] = ("6.1.8", 1),
        ["6.1.10-1"] = ("6.1.9", 1), ["6.1.10-2"] = ("6.1.9", 1), ["6.1.10-3"] = ("6.1.9", 1),
        // Graphics.
        ["6.2.2-1"] = ("6.2.2", 1),
        ["6.2.3-1"] = ("6.2.3", 2), ["6.2.3-2"] = ("6.2.3", 1), ["6.2.3-3"] = ("6.2.3", 1), ["6.2.3-4"] = ("6.2.3", 3),
        ["6.2.4.2-1"] = ("6.2.4.2", 1), ["6.2.4.2-2"] = ("6.2.4.2", 2),
        ["6.2.4.3-2"] = ("6.2.4.3", 2), ["6.2.4.3-3"] = ("6.2.4.3", 3), ["6.2.4.3-4"] = ("6.2.4.3", 4),
        ["6.2.4.4-2"] = ("6.2.4.4", 2), ["6.2.4.4-3"] = ("6.2.4.4", 1),
        ["6.2.5-1"] = ("6.2.5", 1), ["6.2.5-2"] = ("6.2.5", 2), ["6.2.5-4"] = ("6.2.5", 4), ["6.2.5-5"] = ("6.2.5", 5),
        ["6.2.6-1"] = ("6.2.4.6", 1),
        ["6.2.8.1-1"] = ("6.2.7.1", 1), ["6.2.8.1-2"] = ("6.2.7.1", 2), ["6.2.8.1-3"] = ("6.2.7.1", 3), ["6.2.8.1-4"] = ("6.2.7.1", 4),
        ["6.2.8.3-1"] = ("6.2.7.3", 1), ["6.2.8.3-2"] = ("6.2.7.3", 2), ["6.2.8.3-3"] = ("6.2.7.3", 3), ["6.2.8.3-4"] = ("6.2.7.3", 4), ["6.2.8.3-5"] = ("6.2.7.3", 5),
        ["6.2.9.1-1"] = ("6.2.8.1", 1), ["6.2.9.2-1"] = ("6.2.8.2", 1),
        ["6.2.10-1"] = ("6.2.9", 2), ["6.2.10-2"] = ("6.2.9", 1),
        // Fonts.
        ["6.2.11.2-1"] = ("6.2.10.2", 1), ["6.2.11.2-2"] = ("6.2.10.2", 2), ["6.2.11.2-3"] = ("6.2.10.2", 3), ["6.2.11.2-4"] = ("6.2.10.2", 4),
        ["6.2.11.2-5"] = ("6.2.10.2", 5), ["6.2.11.2-6"] = ("6.2.10.2", 6), ["6.2.11.2-7"] = ("6.2.10.2", 7),
        ["6.2.11.3.1-1"] = ("6.2.10.3.1", 1), ["6.2.11.3.2-1"] = ("6.2.10.3.2", 1),
        ["6.2.11.3.3-1"] = ("6.2.10.3.3", 1), ["6.2.11.3.3-2"] = ("6.2.10.3.3", 2), ["6.2.11.3.3-3"] = ("6.2.10.3.3", 3),
        ["6.2.11.4.1-1"] = ("6.2.10.4.1", 1), ["6.2.11.4.1-2"] = ("6.2.10.4.1", 2),
        ["6.2.11.5-1"] = ("6.2.10.5", 1),
        ["6.2.11.6-1"] = ("6.2.10.6", 2), ["6.2.11.6-2"] = ("6.2.10.6", 1), ["6.2.11.6-3"] = ("6.2.10.6", 3), ["6.2.11.6-4"] = ("6.2.10.6", 4),
        ["6.2.11.8-1"] = ("6.2.10.9", 1),
        // Forms.
        ["6.4.1-3"] = ("6.4.1", 2), ["6.4.2-1"] = ("6.4.2", 1), ["6.4.2-2"] = ("6.4.2", 2),
        // Metadata.
        ["6.6.2.1-1"] = ("6.7.2.1", 1),
        // Optional content and presentations.
        ["6.9-1"] = ("6.10", 1), ["6.9-2"] = ("6.10", 2), ["6.9-3"] = ("6.10", 3),
        ["6.10-1"] = ("6.11", 2),
    };

    private static readonly HashSet<string> AnnotationsP4 = new(StringComparer.Ordinal)
    {
        "Text", "Link", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly", "StrikeOut", "Stamp", "Caret", "Ink",
        "Popup", "Widget", "PrinterMark", "TrapNet", "Watermark", "Redact", "Projection",
    };

    private static readonly HashSet<string> ActionsP4 = new(StringComparer.Ordinal)
        { "GoTo", "GoToR", "GoToE", "Thread", "URI", "Named", "SubmitForm", "JavaScript", "RichMediaExecute", "GoToDp" };

    private static readonly Regex MimeType = new(@"^[-\w+\.]+/[-\w+\.]+$", RegexOptions.CultureInvariant);

    /// <summary>6.7.3: pdfaid:part 4, pdfaid:rev 2020, a conformance letter only for PDF/A-4f (and 4e), all with the pdfaid prefix.</summary>
    private void CheckPdfaId4(XmpPacket xmp)
    {
        var partProp = xmp.Get(XmpSchemas.PdfaId, "part");
        if (partProp == null)
        {
            Fail4("6.7.3", 1, "The metadata does not identify the PDF/A part (pdfaid:part).");
            return;
        }
        if (partProp.Value.Text.Trim() != "4") Fail4("6.7.3", 2, $"The metadata claims PDF/A part {partProp.Value.Text}, not 4.");
        if (partProp.Prefix != "pdfaid") Fail4("6.7.3", 4, "pdfaid:part does not use the pdfaid prefix.");
        string? conformance = xmp.Get(XmpSchemas.PdfaId, "conformance")?.Value.Text.Trim();
        if (_level == PdfAConformance.F ? conformance != "F" : conformance != null)
            Fail4("6.7.3", 3, _level == PdfAConformance.F
                ? $"The metadata's conformance (pdfaid:conformance) is \"{conformance}\", not F."
                : $"The metadata gives a conformance level (pdfaid:conformance \"{conformance}\"), which only PDF/A-4e and PDF/A-4f have.");
        var rev = xmp.Get(XmpSchemas.PdfaId, "rev");
        if (rev == null || rev.Value.Text.Trim() != "2020") Fail4("6.7.3", 5, $"The metadata's pdfaid:rev is {(rev == null ? "missing" : $"\"{rev.Value.Text}\"")}, not 2020.");
        else if (rev.Prefix != "pdfaid") Fail4("6.7.3", 6, "pdfaid:rev does not use the pdfaid prefix.");
    }

    /// <summary>The document-level rules PDF/A-4 adds: 6.1.3 (document information), 6.1.12 (version), 6.11, 6.12, 6.2.10.8.</summary>
    private void CheckDocument4()
    {
        // 6.1.3: no document information unless the catalog has /PieceInfo, and then only /ModDate.
        if (_r.Resolve(Trailer["Info"]) is PdfDictionary info)
        {
            if (Catalog?["PieceInfo"] == null)
                Fail4("6.1.3", 4, "The trailer has a document information dictionary (/Info), which PDF/A-4 allows only with page-piece data (/PieceInfo).");
            if (info.Count != 1 || !info.ContainsKey("ModDate"))
                Fail4("6.1.3", 5, "The document information dictionary has entries other than /ModDate.");
        }
        if (Catalog != null)
        {
            if (_r.Resolve(Catalog["Version"]) is PdfName version && !version.Value.StartsWith('2'))
                Fail4("6.1.12", 1, $"The catalog says the document is PDF {version.Value}, not PDF 2.x.");
            if (_r.Resolve(Catalog["Names"]) is PdfDictionary names && names.ContainsKey("AlternatePresentations"))
                Fail4("6.11", 1, "The document has alternate presentations (/AlternatePresentations).");
            if (Catalog.ContainsKey("Requirements")) Fail4("6.12", 1, "The catalog has /Requirements.");
        }
        // 6.2.10.8: replacement text has no private-use characters.
        foreach (var (number, obj) in AllObjects())
        {
            var dict = obj as PdfDictionary ?? (obj as PdfStream)?.Dictionary;
            if (dict == null || _r.Resolve(dict["ActualText"]) is not PdfString text) continue;
            if (text.AsDecodedString().Any(IsPrivateUse))
                Fail4("6.2.10.8", 1, "Replacement text (/ActualText) has private-use characters.", Ref(number));
        }
    }

    /// <summary>The Private Use Area (U+E000 to U+F8FF), or the high surrogate of planes 15 and 16.</summary>
    private static bool IsPrivateUse(char c) => (c >= 0xE000 && c <= 0xF8FF) || (c >= 0xDB80 && c <= 0xDBFF);

    /// <summary>6.3 annotations, 6.4.1 widgets: the PDF 2.0 annotation types, printable and visible, with a normal appearance.</summary>
    private void CheckAnnotation4(PdfDictionary annot, string where)
    {
        string? subtype = annot.GetName("Subtype");
        if (subtype == null || !(AnnotationsP4.Contains(subtype) || (_level == PdfAConformance.F && subtype == "FileAttachment")))
        {
            Fail4("6.3.1", 1, $"A /{subtype} annotation is not allowed.", where);
            return;
        }
        var rect = _r.Resolve(annot["Rect"]) as PdfArray;
        bool zeroArea = rect != null && rect.Count >= 4 && Math.Abs(Num(rect[2]) - Num(rect[0])) < 1e-9 && Math.Abs(Num(rect[3]) - Num(rect[1])) < 1e-9;
        long flags = _r.Resolve(annot["F"]) is PdfInteger f ? f.Value : -1;
        if (flags < 0)
        {
            if (subtype != "Popup" && !zeroArea) Fail4("6.3.2", 1, $"A /{subtype} annotation has no flags (/F).", where);
        }
        else if ((flags & 4) == 0 || (flags & (1 | 2 | 32 | 256)) != 0)
            Fail4("6.3.2", 2, $"A /{subtype} annotation is not set to print, or is hidden.", where);
        if (subtype == "Widget")
        {
            if (annot.ContainsKey("A")) Fail4("6.4.1", 1, "A widget annotation has an action (/A).", where);
        }
        else CheckAdditionalActions4(annot["AA"], $"A /{subtype} annotation", where);

        if (subtype is "Popup" or "Link" or "Projection" || zeroArea) return;
        if (_r.Resolve(annot["AP"]) is not PdfDictionary ap)
        {
            Fail4("6.3.3", 1, $"A /{subtype} annotation has no appearance (/AP).", where);
            return;
        }
        if (ap.Count != 1 || !ap.ContainsKey("N")) Fail4("6.3.3", 2, $"A /{subtype} annotation's appearance has entries other than /N.", where);
        var normal = _r.Resolve(ap["N"]);
        bool button = subtype == "Widget" && FieldType(annot) == "Btn";
        if (button && normal is not PdfDictionary) Fail4("6.3.3", 3, "A button widget's normal appearance is not a dictionary of states.", where);
        else if (!button && normal is not PdfStream) Fail4("6.3.3", 4, $"A /{subtype} annotation's normal appearance is not a stream.", where);
        var usage = new Usage();
        foreach (var appearance in normal is PdfDictionary states ? states.Entries.Values.Select(_r.Resolve).OfType<PdfStream>() : normal is PdfStream one ? new[] { one } : Array.Empty<PdfStream>())
            CheckXObject(WithFormSubtype(appearance), where + ", annotation appearance", usage, 1);
    }

    /// <summary>6.6.1: the allowed actions (JavaScript among them); 6.6.3: additional actions only for the mouse and focus events of annotations.</summary>
    private void CheckActions4()
    {
        if (Catalog != null) CheckAdditionalActions4(Catalog["AA"], "The document catalog", null);
        foreach (var page in _doc.PageTree.Pages)
            CheckAdditionalActions4(page.Dictionary["AA"], "The page", $"page {page.PageNumber}");
        foreach (var (number, obj) in AllObjects())
        {
            if (obj is not PdfDictionary d) continue;
            if (d.GetName("Type") == "Action" || (d.ContainsKey("S") && d.GetName("S") is { } s && KnownActions.Contains(s))) CheckAction4(d, Ref(number));
            foreach (var key in new[] { "A", "OpenAction", "Next" })
                if (d[key] is PdfDictionary direct && direct.ContainsKey("S")) CheckAction4(direct, Ref(number));
        }
    }

    private void CheckAction4(PdfDictionary action, string where)
    {
        if (!_checkedObjects.Add(action)) return;
        string? s = action.GetName("S");
        if (s == null) return;
        if (!ActionsP4.Contains(s)) Fail4("6.6.1", 1, $"A /{s} action is not allowed.", where);
        else if (s == "Named" && action.GetName("N") is { } n && n is not ("NextPage" or "PrevPage" or "FirstPage" or "LastPage"))
            Fail4("6.6.1", 2, $"The named action /{n} is not allowed.", where);
    }

    private void CheckAdditionalActions4(PdfObject? value, string owner, string? where)
    {
        if (_r.Resolve(value) is not PdfDictionary aa) return;
        foreach (var key in aa.Entries.Keys)
            if (key is not ("E" or "X" or "D" or "U" or "Fo" or "Bl"))
                Fail4("6.6.3", 1, $"{owner} has the additional action /{key}.", where);
    }

    /// <summary>
    /// 6.9: each embedded file has /F and /UF, a relationship and a MIME type, and (except in PDF/A-4f) is
    /// itself a PDF/A-1, -2 or -4 file, which is checked by what it claims.
    /// </summary>
    private void CheckEmbeddedFiles4()
    {
        foreach (var (number, obj) in AllObjects())
        {
            var spec = obj as PdfDictionary ?? (obj as PdfStream)?.Dictionary;
            if (spec == null || !spec.ContainsKey("EF")) continue;
            string where = Ref(number);
            if (!spec.ContainsKey("F") || !spec.ContainsKey("UF")) Fail4("6.9", 2, "An embedded file's specification lacks /F or /UF.", where);
            if (spec.GetName("AFRelationship") == null) Fail4("6.9", 4, "An embedded file has no /AFRelationship.", where);
            if (_r.Resolve((_r.Resolve(spec["EF"]) as PdfDictionary)?["F"]) is not PdfStream file) continue;
            if (file.Dictionary.GetName("Subtype") is not { } mime || !MimeType.IsMatch(mime))
                Fail4("6.9", 1, "An embedded file has no valid MIME type (/Subtype).", where);
            if (_level != PdfAConformance.F && Decode(file) is { } data && EmbeddedPart(data) is not (1 or 2 or 4))
                Fail4("6.9", 3, "An embedded file is not a PDF/A-1, PDF/A-2 or PDF/A-4 file (PDF/A-4f allows other files).", where);
        }
    }

    /// <summary>The PDF/A part an embedded file claims, or null when it is not a PDF or claims none.</summary>
    private static int? EmbeddedPart(byte[] data)
    {
        if (!(data.Length > 5 && data[0] == '%' && data[1] == 'P' && data[2] == 'D' && data[3] == 'F')) return null;
        try
        {
            using var embedded = PdfVectorDocument.Open(new PdfMemoryByteSource(data), "Embedded.pdf", certificates: Array.Empty<System.Security.Cryptography.X509Certificates.X509Certificate2>());
            return PdfAValidator.ClaimedFlavor(embedded)?.Part;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
