using System.Globalization;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.PdfA.Xmp;

namespace PdfEngine.Vector.Services;

/// <summary>
/// Changes to the document properties for <see cref="PdfDocumentInfo.WriteProperties"/>. A null
/// value leaves the property as it is; an empty string removes it.
/// </summary>
public sealed record PdfPropertyChanges
{
    public string? Title { get; init; }
    public string? Author { get; init; }
    public string? Subject { get; init; }
    public string? Keywords { get; init; }
    /// <summary>The application that made the original document (/Creator, xmp:CreatorTool).</summary>
    public string? Creator { get; init; }
    /// <summary>The application that wrote the PDF (/Producer, pdf:Producer).</summary>
    public string? Producer { get; init; }
    public DateTimeOffset? CreationDate { get; init; }

    /// <summary>The modification date to record; null records the time of the change. See <see cref="SetModDate"/>.</summary>
    public DateTimeOffset? ModDate { get; init; }

    /// <summary>False leaves /ModDate and xmp:ModifyDate as they are. Default: true.</summary>
    public bool SetModDate { get; init; } = true;

    /// <summary>Other /Info entries by key (a PDF name, without the slash): null or empty removes one.</summary>
    public IReadOnlyDictionary<string, string?>? Custom { get; init; }

    /// <summary>
    /// True (the default) also writes the changes to the XMP metadata stream, creating one when the
    /// document has none, so readers that prefer XMP (PDF 2.0) see the same values.
    /// </summary>
    public bool UpdateXmp { get; init; } = true;
}

public static partial class PdfDocumentInfo
{
    private static readonly string[] Keys = { "Title", "Author", "Subject", "Keywords", "Creator", "Producer" };

    /// <summary>
    /// Writes document properties to the document information dictionary (/Info), and by default to
    /// the XMP metadata, in <paramref name="update"/>. Use it in <see cref="PdfEditableDocument.Apply"/>.
    /// </summary>
    /// <example><code>doc.Apply(u => PdfDocumentInfo.WriteProperties(u, new PdfPropertyChanges { Title = "Report", Author = "Ana" }));</code></example>
    public static void WriteProperties(PdfUpdate update, PdfPropertyChanges changes)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(changes);
        var r = update.Resolver;
        var trailer = update.Document.XrefTable.Trailer ?? throw new InvalidOperationException("The document has no trailer.");

        int infoNumber;
        PdfDictionary info;
        if (trailer["Info"] is PdfIndirectRef infoRef && update.Get(infoRef.ObjectNumber) is PdfDictionary existing)
        {
            infoNumber = infoRef.ObjectNumber;
            info = existing;
        }
        else if (update.NewInfoNumber is int added && update.Get(added) is PdfDictionary addedInfo)
        {
            infoNumber = added;
            info = addedInfo;
        }
        else
        {
            // No /Info, or a direct one: a new indirect dictionary keeps what a direct one had.
            info = r.Resolve(trailer["Info"]) as PdfDictionary ?? new PdfDictionary(new Dictionary<string, PdfObject>());
            infoNumber = update.Add(info);
            update.NewInfoNumber = infoNumber;
        }

        var instant = changes.ModDate ?? DateTimeOffset.Now;
        var entries = new Dictionary<string, PdfObject>(info.Entries);
        void Text(string key, string? value)
        {
            if (value == null) return;
            if (value.Length == 0) entries.Remove(key);
            else entries[key] = PdfObjectWriter.TextString(value);
        }
        Text("Title", changes.Title);
        Text("Author", changes.Author);
        Text("Subject", changes.Subject);
        Text("Keywords", changes.Keywords);
        Text("Creator", changes.Creator);
        Text("Producer", changes.Producer);
        if (changes.CreationDate is { } created) entries["CreationDate"] = PdfObjectWriter.TextString(PdfDate(created));
        if (changes.SetModDate) entries["ModDate"] = PdfObjectWriter.TextString(PdfDate(instant));
        if (changes.Custom != null)
        {
            foreach (var (key, value) in changes.Custom)
            {
                if (string.IsNullOrWhiteSpace(key) || key.Any(c => c <= ' ' || c > '~' || "/()<>[]{}%#".Contains(c)))
                    throw new ArgumentException($"'{key}' is not a usable /Info key.", nameof(changes));
                if (Array.IndexOf(Keys, key) >= 0 || key is "CreationDate" or "ModDate" or "Trapped")
                    throw new ArgumentException($"Set '{key}' with its own property, not in Custom.", nameof(changes));
                Text(key, value ?? string.Empty);
            }
        }
        update.Set(infoNumber, new PdfDictionary(entries));

        if (changes.UpdateXmp) WriteXmp(update, entries, changes, instant);
    }

    private static void WriteXmp(PdfUpdate update, Dictionary<string, PdfObject> info, PdfPropertyChanges changes, DateTimeOffset instant)
    {
        var catalog = update.Catalog;
        var old = PdfAValidator.ReadMetadata(update.Document);
        var props = old is { Error: null } ? new List<XmpProperty>(old.Properties) : new List<XmpProperty>();
        void Set(string ns, string prefix, string name, string? value, Func<string, XmpValue> make)
        {
            if (value == null) return;
            props.RemoveAll(p => p.Namespace == ns && p.Name == name);
            if (value.Length > 0) props.Add(new XmpProperty(ns, prefix, name, make(value)));
        }
        // A new packet carries what /Info has; a packet that exists gets only what changed.
        string? Value(string? changed, string key) =>
            changed ?? (old is { Error: null } ? null : info.TryGetValue(key, out var v) && v is PdfString s ? s.AsDecodedString() : null);
        Set(XmpSchemas.Dc, "dc", "title", Value(changes.Title, "Title"), XmpWriter.LangAlt);
        Set(XmpSchemas.Dc, "dc", "creator", Value(changes.Author, "Author"), a => XmpWriter.Array(XmpKind.Seq, new[] { a }));
        Set(XmpSchemas.Dc, "dc", "description", Value(changes.Subject, "Subject"), XmpWriter.LangAlt);
        Set(XmpSchemas.Pdf, "pdf", "Keywords", Value(changes.Keywords, "Keywords"), XmpWriter.Simple);
        Set(XmpSchemas.Xmp, "xmp", "CreatorTool", Value(changes.Creator, "Creator"), XmpWriter.Simple);
        Set(XmpSchemas.Pdf, "pdf", "Producer", Value(changes.Producer, "Producer"), XmpWriter.Simple);
        if (changes.CreationDate is { } created) Set(XmpSchemas.Xmp, "xmp", "CreateDate", XmpDate(created), XmpWriter.Simple);
        if (changes.SetModDate)
        {
            Set(XmpSchemas.Xmp, "xmp", "ModifyDate", XmpDate(instant), XmpWriter.Simple);
            Set(XmpSchemas.Xmp, "xmp", "MetadataDate", XmpDate(instant), XmpWriter.Simple);
        }

        var stream = PdfObjectWriter.NewStream(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("Metadata"),
            ["Subtype"] = new PdfName("XML"),
        }, XmpWriter.Write(props));
        if (catalog["Metadata"] is PdfIndirectRef metadataRef) update.Set(metadataRef.ObjectNumber, stream);
        else update.Set(update.RootNumber, PdfUpdate.With(catalog, ("Metadata", update.AddRef(stream))));
    }

    private static string XmpDate(DateTimeOffset d) => d.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static string PdfDate(DateTimeOffset d)
    {
        var o = d.Offset;
        string sign = o < TimeSpan.Zero ? "-" : "+";
        return string.Create(CultureInfo.InvariantCulture, $"D:{d:yyyyMMddHHmmss}{sign}{Math.Abs(o.Hours):00}'{Math.Abs(o.Minutes):00}'");
    }

    /// <summary>
    /// Replaces the document's outline (bookmarks) with <paramref name="items"/> in
    /// <paramref name="update"/>; an empty list removes it. Each item goes to its
    /// <see cref="PdfOutlineItem.Destination"/>, or runs its <see cref="PdfOutlineItem.Action"/>
    /// (go-to, remote go-to, URI or named actions; JavaScript and launch actions are refused). An
    /// item with a positive <see cref="PdfOutlineItem.Count"/> is shown open. The list from
    /// <see cref="ReadOutline"/> can be changed and written back.
    /// </summary>
    /// <example>
    /// <code>
    /// doc.Apply(u => PdfDocumentInfo.WriteOutline(u, new[]
    /// {
    ///     new PdfOutlineItem("Introduction", new PdfDestination(0, PdfDestinationFit.Fit, []), null, []),
    ///     new PdfOutlineItem("Results", new PdfDestination(4, PdfDestinationFit.XYZ, [null, 700, null]), null, []),
    /// }));
    /// </code>
    /// </example>
    public static void WriteOutline(PdfUpdate update, IReadOnlyList<PdfOutlineItem> items)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(items);
        var catalog = update.Catalog;
        if (items.Count == 0)
        {
            update.Set(update.RootNumber, PdfUpdate.With(catalog, ("Outlines", null)));
            return;
        }

        int root = update.Add(PdfNull.Instance); // reserved; set once the children are known
        var (first, last, visible) = WriteLevel(update, items, root, 0);
        update.Set(root, new PdfDictionary(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("Outlines"),
            ["First"] = new PdfIndirectRef(first),
            ["Last"] = new PdfIndirectRef(last),
            ["Count"] = new PdfInteger(visible),
        }));
        var entries = new List<(string, PdfObject?)> { ("Outlines", new PdfIndirectRef(root)) };
        // Show the bookmarks panel when the file asks for nothing else.
        if (catalog["PageMode"] == null) entries.Add(("PageMode", new PdfName("UseOutlines")));
        update.Set(update.RootNumber, PdfUpdate.With(catalog, entries.ToArray()));
    }

    /// <returns>The first and last item numbers, and how many items of this level and below are visible.</returns>
    private static (int First, int Last, int Visible) WriteLevel(PdfUpdate update, IReadOnlyList<PdfOutlineItem> items, int parent, int depth)
    {
        if (depth > 64) throw new ArgumentException("The outline is nested more than 64 levels deep.", nameof(items));
        var numbers = items.Select(_ => update.Add(PdfNull.Instance)).ToArray();
        int visible = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i] ?? throw new ArgumentException("The outline has a null item.", nameof(items));
            var entries = new Dictionary<string, PdfObject>
            {
                ["Title"] = PdfObjectWriter.TextString(item.Title ?? string.Empty),
                ["Parent"] = new PdfIndirectRef(parent),
            };
            if (i > 0) entries["Prev"] = new PdfIndirectRef(numbers[i - 1]);
            if (i < items.Count - 1) entries["Next"] = new PdfIndirectRef(numbers[i + 1]);
            if (item.Destination != null) entries["Dest"] = Destination(update, item.Destination, remote: false);
            else if (item.Action != null) entries["A"] = Action(update, item.Action);
            if (item.Color is { Length: 3 } c && c.All(v => v is >= 0 and <= 1) && c.Any(v => v != 0))
                entries["C"] = PdfUpdate.Numbers(c);
            if (item.Style is > 0 and <= 3) entries["F"] = new PdfInteger(item.Style);

            visible++;
            if (item.Children is { Count: > 0 } children)
            {
                var (first, last, below) = WriteLevel(update, children, numbers[i], depth + 1);
                entries["First"] = new PdfIndirectRef(first);
                entries["Last"] = new PdfIndirectRef(last);
                // Open: the descendants that show; closed: minus the number that would (12.3.3).
                entries["Count"] = new PdfInteger(item.IsOpen ? below : -below);
                if (item.IsOpen) visible += below;
            }
            update.Set(numbers[i], new PdfDictionary(entries));
        }
        return (numbers[0], numbers[^1], visible);
    }

    private static PdfObject Destination(PdfUpdate update, PdfDestination destination, bool remote)
    {
        if (destination.PageIndex < 0)
        {
            if (!string.IsNullOrEmpty(destination.Name)) return PdfObjectWriter.TextString(destination.Name);
            throw new ArgumentException("A destination needs a page index or a name.", nameof(destination));
        }
        PdfObject page;
        if (remote) page = new PdfInteger(destination.PageIndex);
        else
        {
            if (destination.PageIndex >= update.Document.PageCount)
                throw new ArgumentOutOfRangeException(nameof(destination), $"Page index {destination.PageIndex} is outside the document's {update.Document.PageCount} pages.");
            page = new PdfIndirectRef(update.Page(destination.PageIndex + 1).Number);
        }
        var (name, count) = destination.Fit switch
        {
            PdfDestinationFit.XYZ => ("XYZ", 3),
            PdfDestinationFit.FitH => ("FitH", 1),
            PdfDestinationFit.FitV => ("FitV", 1),
            PdfDestinationFit.FitR => ("FitR", 4),
            PdfDestinationFit.FitB => ("FitB", 0),
            PdfDestinationFit.FitBH => ("FitBH", 1),
            PdfDestinationFit.FitBV => ("FitBV", 1),
            _ => ("Fit", 0),
        };
        var array = new List<PdfObject> { page, new PdfName(name) };
        for (int i = 0; i < count; i++)
        {
            double? v = destination.Parameters is { } p && i < p.Count ? p[i] : null;
            if (name == "FitR" && v is null) v = 0; // FitR needs all four numbers
            array.Add(v is double d && double.IsFinite(d) ? PdfUpdate.Numbers(d)[0] : PdfNull.Instance);
        }
        return new PdfArray(array);
    }

    private static PdfDictionary Action(PdfUpdate update, PdfAction action)
    {
        var entries = new Dictionary<string, PdfObject> { ["Type"] = new PdfName("Action") };
        switch (action.Kind)
        {
            case PdfActionKind.GoTo when action.Destination != null:
                entries["S"] = new PdfName("GoTo");
                entries["D"] = Destination(update, action.Destination, remote: false);
                break;
            case PdfActionKind.GoToR when !string.IsNullOrEmpty(action.FilePath):
                entries["S"] = new PdfName("GoToR");
                entries["F"] = PdfObjectWriter.TextString(action.FilePath);
                entries["D"] = action.Destination != null ? Destination(update, action.Destination, remote: true)
                    : new PdfArray(new List<PdfObject> { new PdfInteger(0), new PdfName("Fit") });
                break;
            case PdfActionKind.Uri when !string.IsNullOrEmpty(action.Uri):
                // URI is ASCII (12.6.4.8): international characters are percent-encoded.
                entries["S"] = new PdfName("URI");
                var ascii = new System.Text.StringBuilder(action.Uri.Length);
                foreach (var rune in action.Uri.EnumerateRunes())
                {
                    if (rune.Value is >= 0x21 and < 0x7F) ascii.Append((char)rune.Value);
                    else ascii.Append(Uri.EscapeDataString(rune.ToString()));
                }
                entries["URI"] = new PdfString(System.Text.Encoding.ASCII.GetBytes(ascii.ToString()));
                break;
            case PdfActionKind.Named when !string.IsNullOrEmpty(action.Name):
                entries["S"] = new PdfName("Named");
                entries["N"] = new PdfName(action.Name);
                break;
            default:
                throw new NotSupportedException($"An outline item cannot be written with a {action.Kind} action{(action.Kind is PdfActionKind.GoTo or PdfActionKind.GoToR or PdfActionKind.Uri or PdfActionKind.Named ? " without its target" : "")}; use go-to, remote go-to, URI or named actions.");
        }
        return new PdfDictionary(entries);
    }
}
