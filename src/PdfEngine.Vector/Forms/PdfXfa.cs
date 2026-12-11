using System.Text;
using System.Xml;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Services;

namespace PdfEngine.Vector.Forms;

/// <summary>One packet of an XFA form, for example "template", "datasets" or "config".</summary>
/// <param name="Name">The packet name; "xdp" when the form is one stream.</param>
/// <param name="Xml">The packet's XML, decoded as UTF-8.</param>
public sealed record PdfXfaPacket(string Name, string Xml);

/// <summary>A field of the XFA template.</summary>
/// <param name="Path">The field's name with the names of the subforms around it, dot-separated, for example "form1.Address.City".</param>
/// <param name="Ui">The template's UI element: textEdit, checkButton, choiceList, numericEdit, dateTimeEdit, signature, button, … ("" when it has none).</param>
public sealed record PdfXfaField(string Path, string Ui);

/// <summary>A value of the XFA data (the datasets packet's xfa:data).</summary>
/// <param name="Path">The data element's names from the data root, dot-separated, each with its index among same-named siblings: "form1[0].Address[0].City[0]".</param>
/// <param name="Value">The element's text.</param>
public sealed record PdfXfaValue(string Path, string Value);

/// <summary>An XFA form (ISO 32000-1 12.7.8; XFA 3.3).</summary>
/// <param name="Packets">The packets, in file order.</param>
/// <param name="IsDynamic">
/// The form is laid out by the XFA processor (/NeedsRendering true, or the AcroForm has no fields):
/// its pages hold no widgets for its fields, so it cannot be converted to AcroForm here.
/// </param>
/// <param name="Fields">The template's fields.</param>
/// <param name="Values">The data's values.</param>
public sealed record PdfXfaForm(IReadOnlyList<PdfXfaPacket> Packets, bool IsDynamic, IReadOnlyList<PdfXfaField> Fields, IReadOnlyList<PdfXfaValue> Values)
{
    /// <summary>The XML of the packet named <paramref name="name"/>, or null.</summary>
    public string? Packet(string name) => Packets.FirstOrDefault(p => p.Name == name)?.Xml;
}

/// <summary>What <see cref="PdfXfa.ConvertToAcroForm"/> did.</summary>
/// <param name="Filled">The AcroForm fields that were given their XFA value.</param>
/// <param name="Unmatched">XFA values with no AcroForm field (or an option the field does not have, or a read-only field).</param>
public sealed record PdfXfaConversion(IReadOnlyList<string> Filled, IReadOnlyList<string> Unmatched);

/// <summary>
/// Reads XFA forms and converts static ones to plain AcroForm. A static XFA form (the kind most
/// design tools export by default) carries AcroForm widgets for its fields next to the XFA
/// packets; conversion copies the XFA data into those fields, writes their appearances, and
/// removes /XFA and /NeedsRendering, so every PDF reader shows and fills the same form.
/// </summary>
public static class PdfXfa
{
    /// <summary>The longest XFA form read, in characters.</summary>
    public const int MaxCharacters = 64 * 1024 * 1024;

    /// <summary>The most elements read from one packet.</summary>
    public const int MaxElements = 1_000_000;

    private const int MaxDepth = 256;

    /// <summary>The document's XFA form, or null when it has none.</summary>
    /// <exception cref="FormatException">An XFA packet is not well-formed XML or is over the limits.</exception>
    public static PdfXfaForm? Read(PdfVectorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var r = document.Resolver;
        if (r.Resolve(document.Catalog["AcroForm"]) is not PdfDictionary acroForm) return null;
        var packets = new List<PdfXfaPacket>();
        long total = 0;
        void AddPacket(string name, PdfObject? obj)
        {
            if (r.Resolve(obj) is not PdfStream stream) return;
            byte[] data = r.DecodeStream(stream);
            total += data.Length;
            if (total > MaxCharacters) throw new FormatException($"The XFA form is longer than {MaxCharacters / (1024 * 1024)} MB.");
            packets.Add(new PdfXfaPacket(name, Encoding.UTF8.GetString(data)));
        }
        switch (r.Resolve(acroForm["XFA"]))
        {
            case PdfStream:
                AddPacket("xdp", acroForm["XFA"]);
                break;
            case PdfArray array:
                for (int i = 0; i + 1 < array.Count; i += 2)
                    if (r.Resolve(array[i]) is PdfString name) AddPacket(name.AsDecodedString(), array[i + 1]);
                break;
            default:
                return null;
        }
        if (packets.Count == 0) return null;

        // An array splits the XDP between packets (its first and last are the <xdp:xdp> tags), so it is read joined.
        string xdp = string.Concat(packets.Select(p => p.Xml));
        var fields = new List<PdfXfaField>();
        var values = new List<PdfXfaValue>();
        ReadXdp(xdp, fields, values);

        bool needsRendering = r.Resolve(document.Catalog["NeedsRendering"]) is PdfBoolean { Value: true };
        bool hasFields = r.Resolve(acroForm["Fields"]) is PdfArray { Count: > 0 };
        return new PdfXfaForm(packets, needsRendering || !hasFields, fields, values);
    }

    /// <summary>
    /// Converts a static XFA form to AcroForm, as up to two incremental updates: the XFA values are
    /// filled into the matching AcroForm fields (with appearances), then /XFA and /NeedsRendering
    /// are removed. A field matches a value when their names agree after the AcroForm name's
    /// unnamed subforms ("#subform[0]") are dropped: "form1[0].#subform[0].Name[0]" takes the
    /// value of the data element form1/Name. Check boxes are on unless the value is empty or "0".
    /// </summary>
    /// <exception cref="InvalidOperationException">The document has no XFA form.</exception>
    /// <exception cref="NotSupportedException">The form is dynamic (<see cref="PdfXfaForm.IsDynamic"/>).</exception>
    public static PdfXfaConversion ConvertToAcroForm(PdfEditableDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var xfa = Read(document.Vector) ?? throw new InvalidOperationException("The document has no XFA form.");
        if (xfa.IsDynamic)
            throw new NotSupportedException("The XFA form is dynamic: its pages are laid out by the XFA processor and hold no AcroForm fields to convert to.");

        var form = PdfAcroForm.Read(document.Vector);
        var byKey = new Dictionary<string, PdfFormField>(StringComparer.Ordinal);
        foreach (var field in form?.Fields ?? [])
            byKey.TryAdd(Key(field.FullName), field);

        var changes = new List<PdfFieldChange>();
        var filled = new List<string>();
        var unmatched = new List<string>();
        foreach (var value in xfa.Values)
        {
            if (!byKey.TryGetValue(value.Path, out var field) || field.IsReadOnly)
            {
                unmatched.Add(value.Path);
                continue;
            }
            PdfFieldChange? change = field.Kind switch
            {
                PdfFormFieldKind.Text => new PdfFieldChange(field.FullName, Text: value.Value),
                PdfFormFieldKind.ComboBox => new PdfFieldChange(field.FullName, Choice: value.Value),
                PdfFormFieldKind.ListBox => new PdfFieldChange(field.FullName, Selections: value.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries)),
                PdfFormFieldKind.CheckBox => new PdfFieldChange(field.FullName, Checked: value.Value.Length > 0 && value.Value != "0"),
                PdfFormFieldKind.RadioGroup when value.Value.Length == 0 => new PdfFieldChange(field.FullName, Choice: "Off"),
                PdfFormFieldKind.RadioGroup when field.Widgets.Any(w => w.OnState == value.Value) => new PdfFieldChange(field.FullName, Choice: value.Value),
                _ => null,
            };
            if (change == null)
            {
                unmatched.Add(value.Path);
                continue;
            }
            changes.Add(change);
            filled.Add(field.FullName);
        }

        if (changes.Count > 0)
            document.Replace(PdfFormFiller.Apply(document.Vector, document.Bytes, changes));
        document.Apply(update =>
        {
            var catalog = update.Catalog;
            if (update.Resolve(catalog["AcroForm"]) is PdfDictionary acroForm)
            {
                var entries = new Dictionary<string, PdfObject>(acroForm.Entries);
                entries.Remove("XFA");
                var without = new PdfDictionary(entries);
                if (catalog["AcroForm"] is PdfIndirectRef reference) update.Set(reference.ObjectNumber, without);
                else catalog = PdfUpdate.With(catalog, ("AcroForm", without));
            }
            if (catalog.ContainsKey("NeedsRendering"))
            {
                var entries = new Dictionary<string, PdfObject>(catalog.Entries);
                entries.Remove("NeedsRendering");
                catalog = new PdfDictionary(entries);
            }
            if (!ReferenceEquals(catalog, update.Catalog)) update.Set(update.RootNumber, catalog);
        });
        return new PdfXfaConversion(filled, unmatched);
    }

    /// <summary>An AcroForm full name as an XFA data path: unnamed subforms dropped, every part indexed.</summary>
    internal static string Key(string fullName)
    {
        var parts = new List<string>();
        foreach (var part in fullName.Split('.'))
        {
            if (part.Length == 0 || part[0] == '#') continue;
            parts.Add(part.EndsWith(']') && part.Contains('[') ? part : part + "[0]");
        }
        return string.Join('.', parts);
    }

    // ------------------------------------------------------------------ XML

    private static void ReadXdp(string xdp, List<PdfXfaField> fields, List<PdfXfaValue> values)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxCharacters,
            MaxCharactersFromEntities = 0,
            IgnoreProcessingInstructions = true,
            IgnoreComments = true,
            ConformanceLevel = ConformanceLevel.Fragment,
        };
        int elements = 0;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xdp), settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (++elements > MaxElements) throw new FormatException($"The XFA form has more than {MaxElements} elements.");
                if (reader.LocalName == "template" && !reader.IsEmptyElement)
                    Template(reader.ReadSubtree(), fields, ref elements);
                else if (reader.LocalName == "data" && reader.NamespaceURI.StartsWith("http://www.xfa.org/schema/xfa-data/", StringComparison.Ordinal) && !reader.IsEmptyElement)
                    Data(reader.ReadSubtree(), values, ref elements);
            }
        }
        catch (XmlException e)
        {
            throw new FormatException("The XFA form is not well-formed XML: " + e.Message, e);
        }
    }

    /// <summary>The template's fields, with the names of the named subforms (and exclusion groups) around them.</summary>
    private static void Template(XmlReader reader, List<PdfXfaField> fields, ref int elements)
    {
        var names = new Stack<string?>();
        reader.Read(); // <template>
        string? pendingField = null;
        int fieldDepth = -1;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName is "subform" or "exclGroup" && names.Count > 0) names.Pop();
                if (pendingField != null && reader.LocalName == "field" && reader.Depth == fieldDepth)
                {
                    fields.Add(new PdfXfaField(pendingField, ""));
                    pendingField = null;
                }
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (++elements > MaxElements) throw new FormatException($"The XFA form has more than {MaxElements} elements.");
            if (reader.Depth > MaxDepth) throw new FormatException("The XFA template is nested too deeply.");
            switch (reader.LocalName)
            {
                case "subform" or "exclGroup":
                    if (!reader.IsEmptyElement) names.Push(reader.GetAttribute("name"));
                    break;
                case "field":
                    string path = string.Join('.', names.Reverse().Where(n => !string.IsNullOrEmpty(n)).Append(reader.GetAttribute("name") ?? ""));
                    if (reader.IsEmptyElement) fields.Add(new PdfXfaField(path, ""));
                    else
                    {
                        pendingField = path;
                        fieldDepth = reader.Depth;
                    }
                    break;
                case "ui" when pendingField != null && !reader.IsEmptyElement:
                    using (var ui = reader.ReadSubtree())
                    {
                        ui.Read();
                        while (ui.Read())
                            if (ui.NodeType == XmlNodeType.Element)
                            {
                                fields.Add(new PdfXfaField(pendingField, ui.LocalName));
                                pendingField = null;
                                break;
                            }
                    }
                    break;
            }
        }
    }

    /// <summary>The data's leaf elements, each with its indexed path from the data root.</summary>
    private static void Data(XmlReader reader, List<PdfXfaValue> values, ref int elements)
    {
        reader.Read(); // <xfa:data>
        var path = new List<string>();
        var siblings = new Stack<Dictionary<string, int>>();
        siblings.Push(new Dictionary<string, int>());
        var text = new Stack<StringBuilder>();
        var hasChildren = new Stack<bool>();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                {
                    if (++elements > MaxElements) throw new FormatException($"The XFA form has more than {MaxElements} elements.");
                    if (reader.Depth > MaxDepth) throw new FormatException("The XFA data is nested too deeply.");
                    if (hasChildren.Count > 0 && !hasChildren.Peek()) { hasChildren.Pop(); hasChildren.Push(true); }
                    var counts = siblings.Peek();
                    counts.TryGetValue(reader.LocalName, out int index);
                    counts[reader.LocalName] = index + 1;
                    string part = $"{reader.LocalName}[{index}]";
                    if (reader.IsEmptyElement)
                    {
                        values.Add(new PdfXfaValue(string.Join('.', path.Append(part)), ""));
                        break;
                    }
                    path.Add(part);
                    siblings.Push(new Dictionary<string, int>());
                    text.Push(new StringBuilder());
                    hasChildren.Push(false);
                    break;
                }
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                    if (text.Count > 0) text.Peek().Append(reader.Value);
                    break;
                case XmlNodeType.EndElement when path.Count > 0:
                {
                    string value = text.Pop().ToString();
                    if (!hasChildren.Pop()) values.Add(new PdfXfaValue(string.Join('.', path), value));
                    siblings.Pop();
                    path.RemoveAt(path.Count - 1);
                    break;
                }
            }
        }
    }
}
