using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PdfEngine.Geometry;
using PdfEngine.Vector.Color;
using PdfEngine.Vector.Diagnostics;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Parsing;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.PdfA.Xmp;
using PdfEngine.Vector.Services;

namespace PdfEngine.Vector.PrintProduction;

/// <summary>Options for <see cref="PdfXConverter.Convert"/>: the printing condition, the page boxes and the document's title.</summary>
public sealed class PdfXConversionOptions
{
    /// <summary>
    /// The ICC profile of the printing condition: a CMYK output (printer) profile. By default, the output intent profile of
    /// the registered colour profile provider (<see cref="ColorProfiles"/>): none with the built-in provider, RSWOP.icm when
    /// a host registered <c>WindowsColorProfileProvider</c>. Profiles are not shipped with the engine.
    /// </summary>
    public byte[]? OutputProfile { get; init; }
    /// <summary>The printing condition's identifier, such as <c>FOGRA39</c> or <c>CGATS TR 001</c>; by default the profile's description.</summary>
    public string? OutputConditionIdentifier { get; init; }
    /// <summary>A readable description of the printing condition (the output intent's /Info); by default the profile's description.</summary>
    public string? OutputCondition { get; init; }
    /// <summary>The registry the identifier is from.</summary>
    public string RegistryName { get; init; } = "http://www.color.org";
    /// <summary>The title, for a document that has none (PDF/X-4 requires one); by default the file name, else "Untitled".</summary>
    public string? Title { get; init; }
    /// <summary>Whether the document has been trapped (pdf:Trapped and /Trapped); false by default.</summary>
    public bool Trapped { get; init; }
    /// <summary>
    /// The finished page size, in default user space, for pages that have neither a TrimBox nor an ArtBox. By default
    /// such a page is trimmed to its CropBox (or MediaBox).
    /// </summary>
    public PdfRect? TrimBox { get; init; }
    /// <summary>For pages without a BleedBox: the bleed around the TrimBox, in points (kept inside the MediaBox). 0 writes no BleedBox.</summary>
    public double BleedMargin { get; init; }
    /// <summary>Where fonts for embedding come from (the installed fonts by default).</summary>
    public SystemFontCatalog? Fonts { get; init; }
}

public sealed class PdfXConversionResult
{
    public required byte[] Bytes { get; init; }
    /// <summary>What was changed to conform, each with how often.</summary>
    public required IReadOnlyList<string> Changes { get; init; }
    /// <summary>The result checked with <see cref="PdfXValidator"/>: its remaining issues, if any, could not be fixed automatically.</summary>
    public required PdfXReport Report { get; init; }
}

/// <summary>A document PDF/X conversion does not take (an encrypted file) or a printing condition it cannot use.</summary>
/// <remarks>Its <see cref="PdfVectorException.Kind"/> is <see cref="PdfVectorErrorKind.ConversionRefused"/>.</remarks>
public sealed class PdfXConversionRefusedException : PdfVectorException
{
    public PdfXConversionRefusedException(string message) : base(PdfVectorErrorKind.ConversionRefused, message) { }
}

/// <summary>
/// Converts a document to PDF/X-4 (ISO 15930-7:2010) for a CMYK printing condition: a complete rewrite with a PDF 1.6
/// header. Printable annotations and form fields on the page are drawn into the page content; fonts that are not embedded
/// are embedded from the installed fonts; RGB content is given an sRGB default colour space, so it is colour managed to
/// the printing condition; a GTS_PDFX output intent with the profile is written; every page gets a TrimBox (and, if
/// asked, a BleedBox); scripts, forbidden actions, external content and transfer functions are removed (the clean-up
/// PDF/A conversion does); the XMP metadata carries the PDF/X-4 identification. Transparency, layers and device CMYK
/// stay as they are. The result is then checked with <see cref="PdfXValidator"/>.
/// </summary>
public static class PdfXConverter
{
    public static PdfXConversionResult Convert(PdfVectorDocument document, byte[] original, PdfXConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(original);
        options ??= new PdfXConversionOptions();
        if (document.IsEncrypted)
            throw new PdfXConversionRefusedException("The document is encrypted, and PDF/X does not allow encryption. Remove its security first.");
        byte[] profile = options.OutputProfile ?? ColorProfiles.Provider.GetOutputIntentCmykProfile()
            ?? throw new PdfXConversionRefusedException("PDF/X-4 needs the ICC profile of the printing condition, and none was given (PdfXConversionOptions.OutputProfile) or registered.");
        if (PdfAChecker.IccHeader.Read(profile) is not { Space: "CMYK", Class: "prtr" } header || header.Major > 4)
            throw new ArgumentException("The output profile must be a CMYK output (printer) ICC profile, version 4 or earlier.", nameof(options));
        string description = IccDescription(profile) ?? "Custom";
        string identifier = string.IsNullOrWhiteSpace(options.OutputConditionIdentifier) ? description : options.OutputConditionIdentifier!;
        string condition = string.IsNullOrWhiteSpace(options.OutputCondition) ? description : options.OutputCondition!;

        var changes = new List<string>();
        var boxes = PlanBoxes(document, options);

        // 1. Printable annotations and form fields on the page are drawn into it (PDF/X keeps the page area free of them).
        byte[] bytes = original;
        PdfVectorDocument? flattened = null;
        try
        {
            var doc = document;
            if (FlattenAnnotations(document, original, boxes) is { } flat)
            {
                bytes = flat.Bytes;
                flattened = doc = PdfVectorDocument.Open(new PdfMemoryByteSource(bytes), document.FilePath);
                changes.Add($"Drew {flat.Count} printable annotation(s) and form field(s) on the page into its content");
            }

            // 2. Fonts, colour, actions and the rest, as PDF/A-2b conversion does them, with the printing condition as output intent.
            var converted = PdfAConverter.Convert(doc, bytes, new PdfAConversionOptions
            {
                Flavor = PdfAFlavor.A2b,
                CmykProfile = profile,
                Fonts = options.Fonts,
                PrintIntent = true,
            });
            changes.AddRange(converted.Changes.Where(c => !c.StartsWith("Wrote PDF/A", StringComparison.Ordinal)
                && !c.StartsWith("Added a CMYK (SWOP) output intent", StringComparison.Ordinal)
                && !c.StartsWith("Added an sRGB output intent", StringComparison.Ordinal)
                && !c.StartsWith("Made annotations printable", StringComparison.Ordinal)));

            // 3. The PDF/X-4 output intent, boxes, identification and metadata.
            byte[] output;
            using (var pdfa = PdfVectorDocument.Open(new PdfMemoryByteSource(converted.Bytes), document.FilePath))
                output = Finish(pdfa, converted.Bytes, options, boxes, identifier, condition, changes);

            using var result = PdfVectorDocument.Open(new PdfMemoryByteSource(output), document.FilePath);
            return new PdfXConversionResult { Bytes = output, Changes = changes, Report = PdfXValidator.Validate(result, output) };
        }
        finally
        {
            flattened?.Dispose();
        }
    }

    // ------------------------------------------------------------------ page boxes

    /// <summary>A page's boxes as PDF/X wants them: the TrimBox (null when the page has an ArtBox instead), the BleedBox (null for none) and the area annotations must keep off.</summary>
    internal sealed record PageBoxes(PdfRect Media, PdfRect? Trim, PdfRect? Bleed, PdfRect PageArea, bool TrimChanged, bool BleedChanged);

    private static List<PageBoxes> PlanBoxes(PdfVectorDocument doc, PdfXConversionOptions options)
    {
        var r = doc.Resolver;
        var list = new List<PageBoxes>(doc.PageCount);
        foreach (var node in doc.PageTree.Pages)
        {
            var d = node.Dictionary;
            var media = PdfDocumentInfo.ReadRect(PdfDocumentInfo.Inherited(d, "MediaBox", r), r) is { IsEmpty: false } m ? m : new PdfRect(0, 0, 612, 792);
            var crop = PdfDocumentInfo.ReadRect(PdfDocumentInfo.Inherited(d, "CropBox", r), r) is { } c && Intersect(c, media) is { } ci ? ci : media;
            var oldTrim = PdfDocumentInfo.ReadRect(d["TrimBox"], r);
            var art = PdfDocumentInfo.ReadRect(d["ArtBox"], r);
            var oldBleed = PdfDocumentInfo.ReadRect(d["BleedBox"], r);
            PdfRect? trim;
            if (oldTrim is { } t) trim = Intersect(t, media) ?? crop;
            else if (art is { } a && Intersect(a, media) is not null) trim = null; // the ArtBox stands in for it
            else trim = options.TrimBox is { } given && Intersect(given, media) is { } gi ? gi : crop;
            var finished = trim ?? Intersect(art!.Value, media)!.Value;
            PdfRect? bleed = null;
            if (oldBleed is { } b) bleed = Intersect(Union(b, finished), media);
            else if (options.BleedMargin > 0) bleed = Intersect(Expand(finished, options.BleedMargin), media);
            var area = bleed ?? crop;
            list.Add(new PageBoxes(media, trim, bleed, Union(area, finished), trim != null && !Same(trim, oldTrim), bleed != null && !Same(bleed, oldBleed)));
        }
        return list;
    }

    private static PdfRect? Intersect(PdfRect a, PdfRect b)
    {
        double x0 = Math.Max(a.Left, b.Left), y0 = Math.Max(a.Y, b.Y), x1 = Math.Min(a.Right, b.Right), y1 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        return x1 > x0 && y1 > y0 ? new PdfRect(x0, y0, x1 - x0, y1 - y0) : null;
    }

    private static PdfRect Union(PdfRect a, PdfRect b)
    {
        double x0 = Math.Min(a.Left, b.Left), y0 = Math.Min(a.Y, b.Y), x1 = Math.Max(a.Right, b.Right), y1 = Math.Max(a.Y + a.Height, b.Y + b.Height);
        return new PdfRect(x0, y0, x1 - x0, y1 - y0);
    }

    private static PdfRect Expand(PdfRect a, double by) => new(a.X - by, a.Y - by, a.Width + 2 * by, a.Height + 2 * by);

    private static bool Same(PdfRect? a, PdfRect? b) =>
        a is { } x && b is { } y && Math.Abs(x.X - y.X) < 0.001 && Math.Abs(x.Y - y.Y) < 0.001 && Math.Abs(x.Width - y.Width) < 0.001 && Math.Abs(x.Height - y.Height) < 0.001;

    private static PdfArray BoxArray(PdfRect b) => PdfUpdate.Numbers(Math.Round(b.X, 4), Math.Round(b.Y, 4), Math.Round(b.Right, 4), Math.Round(b.Y + b.Height, 4));

    // ------------------------------------------------------------------ annotations

    /// <summary>Annotations PDF/X allows on the page area whatever their flags.</summary>
    private static bool PrintProductionMark(string? subtype) => subtype is "PrinterMark" or "TrapNet";

    private static bool InPageArea(PdfDictionary annotation, PdfRect area, PdfObjectResolver r) =>
        PdfDocumentInfo.ReadRect(annotation["Rect"], r) is { } rect && (rect.IsEmpty ? area.Contains(rect.X, rect.Y) : area.IntersectsWith(rect));

    private static (byte[] Bytes, int Count)? FlattenAnnotations(PdfVectorDocument doc, byte[] bytes, List<PageBoxes> boxes)
    {
        var r = doc.Resolver;
        bool Candidate(PdfDictionary d, int page) =>
            d.GetName("Subtype") is var subtype && subtype is not ("Popup" or "Link") && !PrintProductionMark(subtype)
            && ((d.GetInteger("F") ?? 0) & 4) != 0 && InPageArea(d, boxes[page - 1].PageArea, r);
        bool any = false;
        for (int p = 1; p <= doc.PageCount && !any; p++)
            any = r.Resolve(doc.PageTree.Pages[p - 1].Dictionary["Annots"]) is PdfArray annots && annots.Items.Any(a => r.Resolve(a) is PdfDictionary d && Candidate(d, p));
        if (!any) return null;
        var update = new PdfUpdate(doc, bytes);
        PdfFormService.RefreshWidgetAppearances(doc, update);
        var editor = new PdfAnnotationEditor(update);
        int count = 0;
        for (int p = 1; p <= doc.PageCount; p++)
        {
            int page = p;
            count += editor.FlattenPage(page, false, d => Candidate(d, page));
        }
        editor.Finish();
        return count == 0 ? null : (update.Commit(forceFullRewrite: true), count);
    }

    // ------------------------------------------------------------------ the PDF/X part

    private static byte[] Finish(PdfVectorDocument doc, byte[] bytes, PdfXConversionOptions options, List<PageBoxes> boxes,
        string identifier, string condition, List<string> changes)
    {
        var r = doc.Resolver;
        var update = new PdfUpdate(doc, bytes);
        int trims = 0, bleeds = 0, unprinted = 0;
        for (int p = 1; p <= doc.PageCount && p <= boxes.Count; p++)
        {
            var plan = boxes[p - 1];
            var (number, page) = update.Page(p);
            var edits = new List<(string, PdfObject?)>();
            if (plan.Trim is { } trim && (plan.TrimChanged || page["TrimBox"] == null)) { edits.Add(("TrimBox", BoxArray(trim))); trims++; }
            if (plan.Bleed is { } bleed && (plan.BleedChanged || page["BleedBox"] == null)) { edits.Add(("BleedBox", BoxArray(bleed))); bleeds++; }
            // Annotations left on the page area (they did not print before) must not print now either.
            if (r.Resolve(page["Annots"]) is PdfArray annots)
            {
                var items = annots.Items.ToList();
                bool direct = false;
                for (int i = 0; i < items.Count; i++)
                {
                    if (update.Resolve(items[i]) is not PdfDictionary a || PrintProductionMark(a.GetName("Subtype"))) continue;
                    long flags = a.GetInteger("F") ?? 0;
                    if ((flags & 4) == 0 || !InPageArea(a, plan.PageArea, r)) continue;
                    var changed = PdfUpdate.With(a, ("F", new PdfInteger(flags & ~4L)));
                    if (items[i] is PdfIndirectRef ar) update.Set(ar.ObjectNumber, changed);
                    else { items[i] = changed; direct = true; }
                    unprinted++;
                }
                if (direct)
                {
                    if (page["Annots"] is PdfIndirectRef arrRef) update.Set(arrRef.ObjectNumber, new PdfArray(items));
                    else edits.Add(("Annots", new PdfArray(items)));
                }
            }
            if (edits.Count > 0) update.Set(number, PdfUpdate.With(page, edits.ToArray()));
        }
        if (trims > 0) changes.Add($"Set the TrimBox (finished size) of {trims} page(s)");
        if (bleeds > 0) changes.Add($"Set the BleedBox of {bleeds} page(s)");
        if (unprinted > 0) changes.Add($"Made {unprinted} annotation(s) on the page area non-printing, as they were before");

        // Catalog: one GTS_PDFX output intent with the profile PDF/A conversion embedded; no later PDF version.
        var catalog = update.Catalog;
        var intents = (r.Resolve(catalog["OutputIntents"]) as PdfArray)?.Items ?? [];
        var profileRef = intents.Select(i => r.Resolve(i) as PdfDictionary).FirstOrDefault(i => i?.GetName("S") == "GTS_PDFA1")?["DestOutputProfile"]
            ?? throw new InvalidOperationException("The converted document has no output profile.");
        var intent = new PdfDictionary(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("OutputIntent"),
            ["S"] = new PdfName("GTS_PDFX"),
            ["OutputConditionIdentifier"] = PdfObjectWriter.TextString(identifier),
            ["OutputCondition"] = PdfObjectWriter.TextString(condition),
            ["Info"] = PdfObjectWriter.TextString(condition),
            ["RegistryName"] = PdfObjectWriter.TextString(options.RegistryName),
            ["DestOutputProfile"] = profileRef,
        });
        var kept = intents.Where(i => r.Resolve(i) is PdfDictionary d && d.GetName("S") is not ("GTS_PDFA1" or "GTS_PDFX")).ToList();
        kept.Insert(0, update.AddRef(intent));
        changes.Add($"Added a GTS_PDFX output intent for the printing condition ({identifier})");
        PdfObject? version = catalog["Version"] is { } v && r.Resolve(v) is PdfName { Value: var vn } && string.CompareOrdinal(vn, "1.6") > 0 ? null : catalog["Version"];
        if (catalog["Version"] != null && version == null) changes.Add("Removed the catalog's later PDF version (PDF/X-4 is PDF 1.6)");

        // Metadata.
        var info = r.Resolve(doc.XrefTable.Trailer?["Info"]) as PdfDictionary;
        var old = r.Resolve(catalog["Metadata"]) is PdfStream ms ? XmpPacket.Parse(r.DecodeStream(ms)) : null;
        var props = old?.Error == null ? old?.Properties.Where(p => p.Namespace is not (XmpSchemas.PdfaId or XmpSchemas.PdfaExtension) && p.Namespace != PdfXNamespace).ToList() ?? [] : [];
        bool Has(string ns, string name) => props.Any(p => p.Namespace == ns && p.Name == name);
        void Set(string ns, string prefix, string name, XmpValue value)
        {
            props.RemoveAll(p => p.Namespace == ns && p.Name == name);
            props.Add(new XmpProperty(ns, prefix, name, value));
        }
        string? infoTitle = info != null && r.Resolve(info["Title"]) is PdfString ts && ts.AsDecodedString().Trim().Length > 0 ? ts.AsDecodedString() : null;
        string title = infoTitle ?? options.Title
            ?? (string.IsNullOrEmpty(doc.FilePath) ? null : System.IO.Path.GetFileNameWithoutExtension(doc.FilePath)) ?? "Untitled";
        if (!Has(XmpSchemas.Dc, "title")) Set(XmpSchemas.Dc, "dc", "title", XmpWriter.LangAlt(title));
        string modify = props.FirstOrDefault(p => p.Namespace == XmpSchemas.Xmp && p.Name == "ModifyDate")?.Value.Text
            ?? DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        if (!Has(XmpSchemas.Xmp, "CreateDate")) Set(XmpSchemas.Xmp, "xmp", "CreateDate", XmpWriter.Simple(modify));
        if (!Has(XmpSchemas.Xmp, "ModifyDate")) Set(XmpSchemas.Xmp, "xmp", "ModifyDate", XmpWriter.Simple(modify));
        if (!Has(XmpSchemas.Xmp, "MetadataDate")) Set(XmpSchemas.Xmp, "xmp", "MetadataDate", XmpWriter.Simple(modify));
        if (!Has(XmpSchemas.XmpMM, "DocumentID")) Set(XmpSchemas.XmpMM, "xmpMM", "DocumentID", XmpWriter.Simple("uuid:" + Guid.NewGuid().ToString("D")));
        Set(XmpSchemas.XmpMM, "xmpMM", "InstanceID", XmpWriter.Simple("uuid:" + Guid.NewGuid().ToString("D")));
        if (!Has(XmpSchemas.XmpMM, "VersionID")) Set(XmpSchemas.XmpMM, "xmpMM", "VersionID", XmpWriter.Simple("1"));
        if (!Has(XmpSchemas.XmpMM, "RenditionClass")) Set(XmpSchemas.XmpMM, "xmpMM", "RenditionClass", XmpWriter.Simple("default"));
        Set(XmpSchemas.Pdf, "pdf", "Trapped", XmpWriter.Simple(options.Trapped ? "True" : "False"));
        Set(PdfXNamespace, "pdfxid", "GTS_PDFXVersion", XmpWriter.Simple("PDF/X-4"));
        var metadata = PdfObjectWriter.NewStream(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("Metadata"),
            ["Subtype"] = new PdfName("XML"),
        }, XmpWriter.Write(props));
        update.Set(update.RootNumber, PdfUpdate.With(catalog,
            ("OutputIntents", new PdfArray(kept)), ("Version", version), ("Metadata", update.AddRef(metadata))));
        changes.Add("Wrote PDF/X-4 identification and metadata (XMP)");

        // The document information agrees with the metadata.
        if (doc.XrefTable.Trailer?["Info"] is PdfIndirectRef infoRef && info != null)
        {
            var e = new Dictionary<string, PdfObject>(info.Entries)
            {
                ["GTS_PDFXVersion"] = PdfObjectWriter.TextString("PDF/X-4"),
                ["Trapped"] = new PdfName(options.Trapped ? "True" : "False"),
            };
            if (infoTitle == null) e["Title"] = PdfObjectWriter.TextString(title);
            e.Remove("GTS_PDFXConformance");
            update.Set(infoRef.ObjectNumber, new PdfDictionary(e));
        }
        changes.Add("Wrote a PDF 1.6 file header");
        return PdfAConverter.WritePdf16(doc, update.Objects);
    }

    /// <summary>The PDF/X identification schema (pdfxid).</summary>
    internal const string PdfXNamespace = "http://www.npes.org/pdfx/ns/id/";

    /// <summary>The profile's description (its 'desc' tag, as ICC v2 text or v4 multi-localized Unicode), or null.</summary>
    internal static string? IccDescription(byte[] profile)
    {
        try
        {
            if (profile.Length < 132) return null;
            int Be32(int at) => at + 4 <= profile.Length ? (profile[at] << 24) | (profile[at + 1] << 16) | (profile[at + 2] << 8) | profile[at + 3] : -1;
            int count = Be32(128);
            for (int i = 0; i < count && i < 256; i++)
            {
                int entry = 132 + 12 * i;
                if (entry + 12 > profile.Length) return null;
                if (Encoding.ASCII.GetString(profile, entry, 4) != "desc") continue;
                int offset = Be32(entry + 4), size = Be32(entry + 8);
                if (offset < 0 || size < 12 || offset + size > profile.Length) return null;
                string type = Encoding.ASCII.GetString(profile, offset, 4);
                string? text = null;
                if (type == "desc")
                {
                    int length = Be32(offset + 8);
                    if (length > 0 && offset + 12 + length <= profile.Length) text = Encoding.ASCII.GetString(profile, offset + 12, length);
                }
                else if (type == "mluc" && Be32(offset + 8) > 0)
                {
                    int length = Be32(offset + 20), start = Be32(offset + 24);
                    if (length > 0 && start > 0 && offset + start + length <= profile.Length) text = Encoding.BigEndianUnicode.GetString(profile, offset + start, length);
                }
                text = text?.TrimEnd('\0').Trim();
                return string.IsNullOrEmpty(text) ? null : text;
            }
        }
        catch (ArgumentException) { }
        return null;
    }
}
