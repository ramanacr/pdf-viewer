using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PdfEngine.Geometry;
using PdfEngine.Vector.Color;
using PdfEngine.Vector.Diagnostics;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.PdfA.Xmp;
using PdfEngine.Vector.Services;

namespace PdfEngine.Vector.PrintProduction;

/// <summary>A PDF/X-4 requirement the document does not meet: a short rule name, what is wrong, and the page (null for the whole document).</summary>
public sealed record PdfXIssue(string Rule, string Message, int? Page = null)
{
    public override string ToString() => Page is { } p ? $"{Rule}: {Message} (page {p})" : $"{Rule}: {Message}";
}

/// <summary>The result of <see cref="PdfXValidator.Validate"/>.</summary>
public sealed class PdfXReport
{
    /// <summary>The PDF/X version the document's metadata claims (such as "PDF/X-4"), or null.</summary>
    public string? Claimed { get; init; }
    public IReadOnlyList<PdfXIssue> Issues { get; init; } = Array.Empty<PdfXIssue>();
    public bool IsCompliant => Issues.Count == 0;
}

/// <summary>
/// Checks a document against the main requirements of PDF/X-4 (ISO 15930-7:2010): a file header of PDF 1.6 or earlier, no
/// encryption, one GTS_PDFX output intent with an embedded CMYK, RGB or gray output (printer) profile and an identifier, a
/// TrimBox or ArtBox on every page inside the MediaBox and BleedBox, the XMP identification (pdfxid:GTS_PDFXVersion), title,
/// dates, document and version identifiers, rendition class and trapping key, device colour that matches the output intent
/// (or has a default colour space), embedded fonts, and no printing annotation on the page area. Pages are interpreted as
/// they print, so content in form XObjects, patterns and annotation appearances is checked too.
/// </summary>
/// <remarks>
/// This is not a complete PDF/X-4 validator: optional content configurations, halftones and transfer functions, OPI, PostScript
/// XObjects, the details of ICC profile versions and JPEG 2000 images are not checked. Rule names are this engine's own, not
/// clause numbers of the standard.
/// </remarks>
public static class PdfXValidator
{
    /// <summary>Checks <paramref name="document"/>, whose bytes are <paramref name="bytes"/>.</summary>
    public static PdfXReport Validate(PdfVectorDocument document, byte[] bytes) =>
        ValidateAsync(document, bytes).AsTask().GetAwaiter().GetResult();

    /// <summary>Checks <paramref name="document"/>, whose bytes are <paramref name="bytes"/>.</summary>
    public static async ValueTask<PdfXReport> ValidateAsync(PdfVectorDocument document, byte[] bytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bytes);
        var issues = new List<PdfXIssue>();
        void Add(string rule, string message, int? page = null) => issues.Add(new PdfXIssue(rule, message, page));
        var r = document.Resolver;
        var catalog = document.Catalog;

        // File.
        string? header = HeaderVersion(bytes);
        if (header == null) Add("file-header", "The file does not start with a %PDF- header.");
        else if (string.CompareOrdinal(header, "1.6") > 0) Add("file-header", $"The file header says PDF {header}; PDF/X-4 files are PDF 1.6 or earlier.");
        if (r.Resolve(catalog["Version"]) is PdfName { Value: var version } && string.CompareOrdinal(version, "1.6") > 0)
            Add("file-version", $"The catalog's /Version is {version}; PDF/X-4 files are PDF 1.6 or earlier.");
        if (document.IsEncrypted) Add("encryption", "The file is encrypted; PDF/X does not allow encryption.");

        // Output intent.
        string? intentSpace = null;
        var pdfx = (r.Resolve(catalog["OutputIntents"]) as PdfArray)?.Items.Select(i => r.Resolve(i) as PdfDictionary)
            .Where(i => i?.GetName("S") == "GTS_PDFX").ToList() ?? [];
        if (pdfx.Count == 0) Add("output-intent", "The document has no GTS_PDFX output intent (the printing condition).");
        else if (pdfx.Count > 1) Add("output-intent", "The document has more than one GTS_PDFX output intent.");
        if (pdfx.Count > 0 && pdfx[0] is { } intent)
        {
            if (r.Resolve(intent["OutputConditionIdentifier"]) is not PdfString { RawBytes.Length: > 0 })
                Add("output-intent", "The output intent has no OutputConditionIdentifier.");
            if (intent.ContainsKey("DestOutputProfileRef"))
                Add("output-intent", "The output intent refers to an external profile (DestOutputProfileRef), which only PDF/X-4p allows.");
            if (r.Resolve(intent["DestOutputProfile"]) is not PdfStream profile)
                Add("output-intent", "The output intent has no embedded profile (DestOutputProfile).");
            else
            {
                byte[]? data = null;
                try { data = r.DecodeStream(profile); }
                catch (PdfVectorException) { }
                if (data == null || PdfAChecker.IccHeader.Read(data) is not { } icc)
                    Add("output-intent", "The output intent's profile is not a valid ICC profile.");
                else if (icc.Class != "prtr" || icc.Space is not ("CMYK" or "RGB " or "GRAY"))
                    Add("output-intent", $"The output intent's profile is a '{icc.Class.Trim()}' profile for {icc.Space.Trim()}, not an output (printer) profile for CMYK, RGB or gray.");
                else intentSpace = icc.Space;
            }
        }

        // Metadata.
        XmpPacket? xmp = null;
        if (r.Resolve(catalog["Metadata"]) is PdfStream metadata)
        {
            try { xmp = XmpPacket.Parse(r.DecodeStream(metadata)); }
            catch (Exception ex) when (ex is PdfVectorException or FormatException or System.Xml.XmlException) { xmp = null; }
            if (xmp?.Error != null) xmp = null;
        }
        string? claimed = xmp?.Simple(PdfXConverter.PdfXNamespace, "GTS_PDFXVersion");
        if (xmp == null) Add("metadata", "The document has no readable XMP metadata stream.");
        else
        {
            if (claimed != "PDF/X-4") Add("metadata", claimed == null ? "The metadata has no pdfxid:GTS_PDFXVersion." : $"The metadata's pdfxid:GTS_PDFXVersion is \"{claimed}\", not \"PDF/X-4\".");
            if (xmp.Get(XmpSchemas.Dc, "title") == null) Add("metadata", "The metadata has no title (dc:title).");
            foreach (var (ns, name, label) in new[]
            {
                (XmpSchemas.Xmp, "CreateDate", "xmp:CreateDate"), (XmpSchemas.Xmp, "ModifyDate", "xmp:ModifyDate"),
                (XmpSchemas.XmpMM, "DocumentID", "xmpMM:DocumentID"), (XmpSchemas.XmpMM, "VersionID", "xmpMM:VersionID"),
                (XmpSchemas.XmpMM, "RenditionClass", "xmpMM:RenditionClass"),
            })
            {
                if (xmp.Get(ns, name) == null) Add("metadata", $"The metadata has no {label}.");
            }
            string? trapped = xmp.Simple(XmpSchemas.Pdf, "Trapped");
            if (trapped is not ("True" or "False")) Add("metadata", trapped == null ? "The metadata has no pdf:Trapped." : $"The metadata's pdf:Trapped is \"{trapped}\", not True or False.");
            if (r.Resolve(document.XrefTable.Trailer?["Info"]) is PdfDictionary info && info["Trapped"] is { } infoTrapped
                && !(r.Resolve(infoTrapped) is PdfName { Value: var t } && t == trapped))
                Add("metadata", "The document information's /Trapped does not agree with pdf:Trapped.");
        }

        // Pages: boxes and annotations.
        var r2 = r;
        for (int p = 1; p <= document.PageCount; p++)
        {
            var d = document.PageTree.Pages[p - 1].Dictionary;
            var media = PdfDocumentInfo.ReadRect(PdfDocumentInfo.Inherited(d, "MediaBox", r2), r2);
            var trim = PdfDocumentInfo.ReadRect(d["TrimBox"], r2);
            var art = PdfDocumentInfo.ReadRect(d["ArtBox"], r2);
            var bleed = PdfDocumentInfo.ReadRect(d["BleedBox"], r2);
            var crop = PdfDocumentInfo.ReadRect(PdfDocumentInfo.Inherited(d, "CropBox", r2), r2);
            if (trim == null && art == null) Add("page-boxes", "The page has neither a TrimBox nor an ArtBox.", p);
            if (media is { } m)
            {
                foreach (var (name, box) in new[] { ("TrimBox", trim), ("ArtBox", art), ("BleedBox", bleed) })
                    if (box is { } b && !Inside(b, m)) Add("page-boxes", $"The {name} is not inside the MediaBox.", p);
            }
            if (bleed is { } bl && (trim ?? art) is { } finished && !Inside(finished, bl))
                Add("page-boxes", $"The {(trim != null ? "TrimBox" : "ArtBox")} is not inside the BleedBox.", p);
            var area = bleed ?? crop ?? media;
            if (area is { } pageArea && r2.Resolve(d["Annots"]) is PdfArray annots)
            {
                foreach (var a in annots.Items.Select(r2.Resolve).OfType<PdfDictionary>())
                {
                    string? subtype = a.GetName("Subtype");
                    if (subtype is "PrinterMark" or "TrapNet" || ((a.GetInteger("F") ?? 0) & 4) == 0) continue;
                    if (PdfDocumentInfo.ReadRect(a["Rect"], r2) is { } rect && (rect.IsEmpty ? pageArea.Contains(rect.X, rect.Y) : pageArea.IntersectsWith(rect)))
                        Add("annotations", $"A printing /{subtype} annotation is on the page area (only printer's marks and trap networks may be).", p);
                }
            }
        }

        // Content: device colour against the output intent, and fonts.
        var observer = new ContentObserver(intentSpace);
        for (int p = 1; p <= document.PageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            observer.Page = p;
            try { await document.ObservePageAsync(p, observer, cancellationToken).ConfigureAwait(false); }
            catch (PdfVectorException ex) when (ex is not Parsing.PdfDataNotLoadedException)
            {
                Add("content", $"The page could not be read ({ex.GetType().Name}); its content was not checked.", p);
            }
        }
        issues.AddRange(observer.Issues);
        return new PdfXReport { Claimed = claimed, Issues = issues };
    }

    private static bool Inside(PdfRect inner, PdfRect outer, double tolerance = 0.01) =>
        inner.X >= outer.X - tolerance && inner.Y >= outer.Y - tolerance
        && inner.Right <= outer.Right + tolerance && inner.Y + inner.Height <= outer.Y + outer.Height + tolerance;

    private static string? HeaderVersion(byte[] bytes)
    {
        int limit = Math.Min(bytes.Length, 1024);
        string start = Encoding.Latin1.GetString(bytes, 0, limit);
        int at = start.IndexOf("%PDF-", StringComparison.Ordinal);
        if (at < 0 || at + 8 > start.Length) return null;
        return start.Substring(at + 5, 3);
    }

    private sealed class ContentObserver : IPdfPaintObserver
    {
        private readonly string? _intent;
        private readonly HashSet<(string Rule, int Page)> _reported = new();
        private readonly HashSet<PdfFont> _fonts = new(ReferenceEqualityComparer.Instance);

        public ContentObserver(string? intentSpace) => _intent = intentSpace;

        public int Page { get; set; }
        public List<PdfXIssue> Issues { get; } = new();

        public void OnPaint(PdfPaintEvent paint)
        {
            if (paint.Font is { IsType3: false } font && paint.Kind == PdfPaintKind.Text && !paint.Invisible
                && font.EmbeddedProgramKind == PdfFontProgramKind.None && _fonts.Add(font))
            {
                string name = string.IsNullOrEmpty(font.BaseFont) ? "(unnamed)" : font.BaseFont;
                Issues.Add(new PdfXIssue("fonts", $"Font \"{name}\" ({font.Subtype}) is not embedded.", Page));
            }
            if (paint.Invisible || paint.ColorSpace is not { } space || paint.Kind == PdfPaintKind.TransparencyGroup || _intent == null) return;
            string? device = DeviceSpace(space, 0);
            string? problem = (device, _intent) switch
            {
                ("DeviceRGB", not "RGB ") => "DeviceRGB colour is used, but the output intent is not RGB and there is no DefaultRGB colour space.",
                ("DeviceCMYK", not "CMYK") => "DeviceCMYK colour is used, but the output intent is not CMYK and there is no DefaultCMYK colour space.",
                _ => null,
            };
            if (problem != null && _reported.Add((device!, Page))) Issues.Add(new PdfXIssue("colour", problem, Page));
        }

        /// <summary>The device space painted with (through Indexed and Pattern bases), or null.</summary>
        private static string? DeviceSpace(PdfColorSpace space, int depth)
        {
            if (depth > 8) return null;
            return space switch
            {
                PdfColorSpace.IndexedColorSpace indexed => DeviceSpace(indexed.BaseColorSpace, depth + 1),
                { IsPattern: true } => space.PatternBaseColorSpace is { } b ? DeviceSpace(b, depth + 1) : null,
                _ => space.Name is "DeviceRGB" or "DeviceCMYK" ? space.Name : null,
            };
        }
    }
}
