using System.Text;
using System.Xml;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.PdfA.Xmp;
using PdfEngine.Vector.Services;

namespace PdfEngine.Vector.Invoices;

/// <summary>A Factur-X / ZUGFeRD profile: how much of the invoice the XML carries.</summary>
public enum PdfFacturXProfile
{
    /// <summary>MINIMUM: the invoice's header data only (not a valid invoice in some countries).</summary>
    Minimum,
    /// <summary>BASIC WL: header data without lines.</summary>
    BasicWL,
    /// <summary>BASIC: a subset of EN 16931 with lines.</summary>
    Basic,
    /// <summary>EN 16931 (COMFORT in ZUGFeRD 2.0): the European semantic standard.</summary>
    EN16931,
    /// <summary>EXTENDED: EN 16931 with more data.</summary>
    Extended,
    /// <summary>XRECHNUNG: the German CIUS of EN 16931 (file name xrechnung.xml).</summary>
    XRechnung,
}

/// <summary>Options for <see cref="PdfFacturX.Create"/>.</summary>
public sealed record PdfFacturXOptions
{
    /// <summary>The profile written to the metadata; null reads it from the XML's guideline ID (ExchangedDocumentContext).</summary>
    public PdfFacturXProfile? Profile { get; init; }
    /// <summary>The file's relationship to the document (/AFRelationship); null: Data for MINIMUM and BASIC WL, Alternative otherwise.</summary>
    public string? Relationship { get; init; }
    /// <summary>Fonts, colour profiles and the rest of the PDF/A-3b conversion; the flavour is always PDF/A-3b.</summary>
    public PdfAConversionOptions? Conversion { get; init; }
    /// <summary>The embedded file's dates; now by default.</summary>
    public DateTime? Modified { get; init; }
}

/// <summary>What <see cref="PdfFacturX.Create"/> wrote.</summary>
/// <param name="Bytes">The PDF/A-3b file with the invoice XML.</param>
/// <param name="Profile">The profile written to the metadata.</param>
/// <param name="FileName">The embedded file's name: factur-x.xml, or xrechnung.xml for XRECHNUNG.</param>
/// <param name="Report">The result checked as PDF/A-3b: its remaining issues could not be fixed automatically.</param>
/// <param name="Changes">What the PDF/A conversion changed.</param>
public sealed record PdfFacturXResult(byte[] Bytes, PdfFacturXProfile Profile, string FileName, PdfAReport Report, IReadOnlyList<string> Changes);

/// <summary>The invoice of a Factur-X / ZUGFeRD / XRechnung PDF.</summary>
/// <param name="FileName">The embedded file's name.</param>
/// <param name="Xml">The invoice XML.</param>
/// <param name="Profile">The profile the XML's guideline ID names, or null when it names none known.</param>
/// <param name="ConformanceLevel">The metadata's fx:ConformanceLevel, or null.</param>
/// <param name="Version">The metadata's fx:Version, or null.</param>
/// <param name="Relationship">The file's /AFRelationship, or null.</param>
public sealed record PdfFacturXInvoice(string FileName, byte[] Xml, PdfFacturXProfile? Profile, string? ConformanceLevel, string? Version, string? Relationship);

/// <summary>
/// Factur-X 1.0 and ZUGFeRD 2.x hybrid invoices: a PDF/A-3 document that carries the invoice as
/// UN/CEFACT Cross Industry Invoice XML. <see cref="Create"/> embeds the XML (associated with the
/// document, with its relationship and MIME type), converts the document to PDF/A-3b and adds
/// the Factur-X metadata with its PDF/A extension schema; <see cref="Read"/> takes the invoice out.
/// The XML is checked to be a Cross Industry Invoice, not validated against the schema or the
/// EN 16931 business rules.
/// </summary>
public static class PdfFacturX
{
    /// <summary>The Factur-X metadata namespace (prefix fx).</summary>
    public const string Namespace = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";

    /// <summary>The Cross Industry Invoice root namespace.</summary>
    public const string CrossIndustryInvoiceNamespace = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";

    /// <summary>The longest invoice XML read, in bytes.</summary>
    public const int MaxXmlBytes = 64 * 1024 * 1024;

    private static readonly string[] InvoiceFileNames = ["factur-x.xml", "zugferd-invoice.xml", "xrechnung.xml"];

    /// <summary>The profile the XML's guideline ID (rsm:ExchangedDocumentContext/ram:GuidelineSpecifiedDocumentContextParameter/ram:ID) names.</summary>
    /// <exception cref="FormatException">The XML is not a Cross Industry Invoice.</exception>
    public static PdfFacturXProfile? DetectProfile(byte[] xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return Profile(GuidelineId(xml));
    }

    /// <summary>The profile a guideline ID names, or null.</summary>
    public static PdfFacturXProfile? Profile(string? guidelineId) => guidelineId?.Trim() switch
    {
        null or "" => null,
        "urn:factur-x.eu:1p0:minimum" => PdfFacturXProfile.Minimum,
        "urn:factur-x.eu:1p0:basicwl" => PdfFacturXProfile.BasicWL,
        "urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic" => PdfFacturXProfile.Basic,
        "urn:cen.eu:en16931:2017" => PdfFacturXProfile.EN16931,
        var id when id.StartsWith("urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", StringComparison.Ordinal)
                 || id.StartsWith("urn:cen.eu:en16931:2017#conformant#urn:zugferd.de:2p0:extended", StringComparison.Ordinal) => PdfFacturXProfile.Extended,
        var id when id.StartsWith("urn:cen.eu:en16931:2017#compliant#urn:xoev-de:kosit:standard:xrechnung", StringComparison.Ordinal)
                 || id.StartsWith("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung", StringComparison.Ordinal) => PdfFacturXProfile.XRechnung,
        _ => null,
    };

    /// <summary>The metadata's name for a profile (fx:ConformanceLevel).</summary>
    public static string ConformanceLevel(PdfFacturXProfile profile) => profile switch
    {
        PdfFacturXProfile.Minimum => "MINIMUM",
        PdfFacturXProfile.BasicWL => "BASIC WL",
        PdfFacturXProfile.Basic => "BASIC",
        PdfFacturXProfile.EN16931 => "EN 16931",
        PdfFacturXProfile.Extended => "EXTENDED",
        PdfFacturXProfile.XRechnung => "XRECHNUNG",
        _ => throw new ArgumentOutOfRangeException(nameof(profile)),
    };

    /// <summary>
    /// Makes a Factur-X / ZUGFeRD invoice from a document and its invoice XML: the XML is embedded
    /// (replacing an invoice file already there), the document is converted to PDF/A-3b, and the
    /// Factur-X metadata is added as an incremental update. Check <see cref="PdfFacturXResult.Report"/>.
    /// </summary>
    /// <exception cref="FormatException">The XML is not a Cross Industry Invoice.</exception>
    /// <exception cref="ArgumentException">No profile is given and the XML names none known.</exception>
    public static PdfFacturXResult Create(PdfVectorDocument document, byte[] original, byte[] invoiceXml, PdfFacturXOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(invoiceXml);
        options ??= new PdfFacturXOptions();
        var profile = options.Profile ?? DetectProfile(invoiceXml)
            ?? throw new ArgumentException("The invoice XML names no known Factur-X / ZUGFeRD profile; give one in the options.", nameof(options));
        if (options.Profile != null) GuidelineId(invoiceXml); // still checks that it is a Cross Industry Invoice
        string fileName = profile == PdfFacturXProfile.XRechnung ? "xrechnung.xml" : "factur-x.xml";
        string relationship = options.Relationship ?? (profile is PdfFacturXProfile.Minimum or PdfFacturXProfile.BasicWL ? "Data" : "Alternative");

        // 1. Embed the XML, associated with the document.
        var update = new PdfUpdate(document, original);
        var entries = PdfAttachments.EmbeddedFiles(document)
            .Where(e => !InvoiceFileNames.Contains(e.Key, StringComparer.OrdinalIgnoreCase)).ToList();
        var spec = PdfUpdate.With(PdfAttachments.NewFileSpec(update, fileName, invoiceXml, "Invoice", "text/xml", options.Modified),
            ("AFRelationship", new PdfName(relationship)));
        var specRef = update.AddRef(spec);
        entries.Add((fileName, specRef));
        PdfAttachments.WriteEmbeddedFiles(update, entries);
        var catalog = update.Catalog;
        var af = (update.Resolve(catalog["AF"]) as PdfArray)?.Items
            .Where(i => !(update.Resolve(i) is PdfDictionary d && d["UF"] is PdfString s && InvoiceFileNames.Contains(s.AsDecodedString(), StringComparer.OrdinalIgnoreCase)))
            .ToList() ?? [];
        af.Add(specRef);
        update.Set(update.RootNumber, PdfUpdate.With(catalog, ("AF", new PdfArray(af))));
        byte[] embedded = update.Commit();

        // 2. PDF/A-3b.
        var conversion = options.Conversion ?? new PdfAConversionOptions();
        var converted = Convert(embedded, conversion);

        // 3. The Factur-X metadata, with its extension schema.
        using var doc = PdfVectorDocument.OpenAsync(converted.Bytes).AsTask().GetAwaiter().GetResult();
        var metadataUpdate = new PdfUpdate(doc, converted.Bytes);
        var root = metadataUpdate.Catalog;
        var packet = root["Metadata"] is { } m && metadataUpdate.Resolve(m) is PdfStream old ? XmpPacket.Parse(doc.Resolver.DecodeStream(old)) : null;
        var properties = packet?.Error == null ? packet?.Properties.Where(p => p.Namespace != Namespace && p.Namespace != XmpSchemas.PdfaExtension).ToList() ?? [] : [];
        properties.Add(new XmpProperty(Namespace, "fx", "DocumentType", XmpWriter.Simple("INVOICE")));
        properties.Add(new XmpProperty(Namespace, "fx", "DocumentFileName", XmpWriter.Simple(fileName)));
        properties.Add(new XmpProperty(Namespace, "fx", "Version", XmpWriter.Simple("1.0")));
        properties.Add(new XmpProperty(Namespace, "fx", "ConformanceLevel", XmpWriter.Simple(ConformanceLevel(profile))));
        properties.Add(new XmpProperty(XmpSchemas.PdfaExtension, "pdfaExtension", "schemas", ExtensionSchemas(packet)));
        var metadata = PdfObjectWriter.NewStream(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("Metadata"),
            ["Subtype"] = new PdfName("XML"),
        }, XmpWriter.Write(properties));
        if (root["Metadata"] is PdfIndirectRef metadataRef) metadataUpdate.Set(metadataRef.ObjectNumber, metadata);
        else metadataUpdate.Set(metadataUpdate.RootNumber, PdfUpdate.With(root, ("Metadata", metadataUpdate.AddRef(metadata))));
        byte[] bytes = metadataUpdate.Commit();

        using var result = PdfVectorDocument.OpenAsync(bytes).AsTask().GetAwaiter().GetResult();
        var report = PdfAValidator.Validate(result, bytes, PdfAFlavor.A3b);
        return new PdfFacturXResult(bytes, profile, fileName, report, converted.Changes);
    }

    /// <summary>The invoice of a Factur-X / ZUGFeRD / XRechnung PDF, or null when it carries none.</summary>
    public static PdfFacturXInvoice? Read(PdfVectorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var attachments = PdfAttachments.List(document, includeAnnotations: false);
        // The metadata names the file; otherwise the names the standards use are tried.
        XmpPacket? xmp = null;
        if (document.Resolver.Resolve(document.Catalog["Metadata"]) is PdfStream metadata)
        {
            try { xmp = XmpPacket.Parse(document.Resolver.DecodeStream(metadata)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { xmp = null; }
        }
        string? named = xmp?.Simple(Namespace, "DocumentFileName");
        var attachment = attachments.FirstOrDefault(a => named != null && string.Equals(a.Name, named, StringComparison.OrdinalIgnoreCase))
            ?? attachments.FirstOrDefault(a => InvoiceFileNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase));
        if (attachment == null) return null;
        byte[] xml = PdfAttachments.Extract(document, attachment.Index);
        PdfFacturXProfile? profile;
        try { profile = DetectProfile(xml); }
        catch (FormatException) { profile = null; }
        string? relationship = document.Resolver.Resolve(PdfAttachments.EmbeddedFileSpec(document, attachment.Index)) is PdfDictionary spec
            ? spec.GetName("AFRelationship") : null;
        return new PdfFacturXInvoice(attachment.Name, xml, profile, xmp?.Simple(Namespace, "ConformanceLevel"), xmp?.Simple(Namespace, "Version"), relationship);
    }

    // ------------------------------------------------------------------ helpers

    private static PdfAConversionResult Convert(byte[] bytes, PdfAConversionOptions options)
    {
        var a3 = new PdfAConversionOptions
        {
            Flavor = PdfAFlavor.A3b,
            Rasterizer = options.Rasterizer,
            Flattening = options.Flattening,
            Fonts = options.Fonts,
            CmykProfile = options.CmykProfile,
            AnnotationAppearance = options.AnnotationAppearance,
        };
        using var doc = PdfVectorDocument.OpenAsync(bytes).AsTask().GetAwaiter().GetResult();
        return PdfAConverter.Convert(doc, bytes, a3);
    }

    /// <summary>The packet's extension schemas other than Factur-X's, and the Factur-X one (PDF/A-3 6.6.2.3.3).</summary>
    private static XmpValue ExtensionSchemas(XmpPacket? packet)
    {
        var bag = new XmpValue { Kind = XmpKind.Bag };
        if (packet?.Error == null && packet?.Get(XmpSchemas.PdfaExtension, "schemas") is { Value.Kind: XmpKind.Bag } existing)
            foreach (var schema in existing.Value.Items)
                if (schema.Field(XmpSchemas.PdfaSchema, "namespaceURI")?.Text != Namespace) bag.Items.Add(schema);

        var fx = new XmpValue { Kind = XmpKind.Struct };
        fx.Fields.Add(new XmpProperty(XmpSchemas.PdfaSchema, "pdfaSchema", "schema", XmpWriter.Simple("Factur-X PDFA Extension Schema")));
        fx.Fields.Add(new XmpProperty(XmpSchemas.PdfaSchema, "pdfaSchema", "namespaceURI", XmpWriter.Simple(Namespace)));
        fx.Fields.Add(new XmpProperty(XmpSchemas.PdfaSchema, "pdfaSchema", "prefix", XmpWriter.Simple("fx")));
        var props = new XmpValue { Kind = XmpKind.Seq };
        foreach (var (name, description) in new[]
        {
            ("DocumentFileName", "The name of the embedded XML document"),
            ("DocumentType", "The type of the hybrid document in capital letters, e.g. INVOICE or ORDER"),
            ("Version", "The actual version of the standard applying to the embedded XML document"),
            ("ConformanceLevel", "The conformance level of the embedded XML document"),
        })
        {
            var p = new XmpValue { Kind = XmpKind.Struct };
            p.Fields.Add(new XmpProperty(XmpSchemas.PdfaProperty, "pdfaProperty", "name", XmpWriter.Simple(name)));
            p.Fields.Add(new XmpProperty(XmpSchemas.PdfaProperty, "pdfaProperty", "valueType", XmpWriter.Simple("Text")));
            p.Fields.Add(new XmpProperty(XmpSchemas.PdfaProperty, "pdfaProperty", "category", XmpWriter.Simple("external")));
            p.Fields.Add(new XmpProperty(XmpSchemas.PdfaProperty, "pdfaProperty", "description", XmpWriter.Simple(description)));
            props.Items.Add(p);
        }
        fx.Fields.Add(new XmpProperty(XmpSchemas.PdfaSchema, "pdfaSchema", "property", props));
        bag.Items.Add(fx);
        return bag;
    }

    /// <summary>The guideline ID of a Cross Industry Invoice; null when it has none.</summary>
    private static string? GuidelineId(byte[] xml)
    {
        if (xml.Length > MaxXmlBytes) throw new FormatException($"The invoice XML is longer than {MaxXmlBytes / (1024 * 1024)} MB.");
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            IgnoreProcessingInstructions = true,
            IgnoreComments = true,
        };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), settings);
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "CrossIndustryInvoice" || reader.NamespaceURI != CrossIndustryInvoiceNamespace)
                throw new FormatException("The XML is not a UN/CEFACT Cross Industry Invoice (its root is not rsm:CrossIndustryInvoice).");
            bool inContext = false, inGuideline = false;
            int contextDepth = -1, guidelineDepth = -1;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement)
                {
                    if (inGuideline && reader.Depth == guidelineDepth) inGuideline = false;
                    else if (inContext && reader.Depth == contextDepth) return null;
                    continue;
                }
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (!inContext && reader.Depth == 1 && reader.LocalName == "ExchangedDocumentContext")
                {
                    if (reader.IsEmptyElement) return null;
                    inContext = true;
                    contextDepth = reader.Depth;
                }
                else if (inContext && !inGuideline && reader.LocalName == "GuidelineSpecifiedDocumentContextParameter" && !reader.IsEmptyElement)
                {
                    inGuideline = true;
                    guidelineDepth = reader.Depth;
                }
                else if (inGuideline && reader.LocalName == "ID")
                    return reader.ReadElementContentAsString();
                else if (reader.Depth == 1 && inContext) return null;
            }
            return null;
        }
        catch (XmlException e)
        {
            throw new FormatException("The invoice XML is not well-formed: " + e.Message, e);
        }
    }
}
