using System.Globalization;
using System.Text;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Parsing;

namespace PdfEngine.Vector.Services;

/// <summary>A layer: an optional content group (ISO 32000-2 8.11.2).</summary>
/// <param name="ObjectNumber">The group's object number; it identifies the layer in the other calls.</param>
/// <param name="Name">The name a viewer's layer panel shows.</param>
/// <param name="VisibleByDefault">Shown in the default configuration (/OCProperties /D).</param>
/// <param name="IsVisible">Shown now in this document's display lists (<see cref="PdfVectorDocument.SetLayerVisible"/>).</param>
/// <param name="Locked">The default configuration does not let the user change it (/Locked).</param>
/// <param name="Intent">The group's /Intent names, for example "View" or "Design".</param>
public sealed record PdfLayer(int ObjectNumber, string Name, bool VisibleByDefault, bool IsVisible, bool Locked, IReadOnlyList<string> Intent);

/// <summary>An entry of the layer panel: a layer, or a label that groups the entries below it.</summary>
/// <param name="Layer">The layer, or null for a label.</param>
/// <param name="Label">The text of a label, or null for a layer.</param>
/// <param name="Children">The entries nested under this one.</param>
public sealed record PdfLayerNode(PdfLayer? Layer, string? Label, IReadOnlyList<PdfLayerNode> Children);

/// <summary>The layers of a document and the order its layer panel shows them in.</summary>
/// <param name="Layers">Every layer, in /OCProperties /OCGs order.</param>
/// <param name="Panel">The default configuration's /Order tree; empty when the document gives none.</param>
public sealed record PdfLayerSet(IReadOnlyList<PdfLayer> Layers, IReadOnlyList<PdfLayerNode> Panel);

/// <summary>
/// Reads and writes layers (optional content). <see cref="Read"/> lists them; the other methods
/// change the file in a <see cref="PdfUpdate"/>, for example in <see cref="PdfEditableDocument.Apply"/>:
/// add a layer, rename it, set whether it shows by default, and draw new content in it. To show or
/// hide a layer only on screen, use <see cref="PdfVectorDocument.SetLayerVisible"/>.
/// </summary>
public static class PdfLayers
{
    private const int MaxPanelDepth = 32;

    /// <summary>The document's layers, or an empty set when it has none.</summary>
    public static PdfLayerSet Read(PdfVectorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var r = document.Resolver;
        if (r.Resolve(document.Catalog["OCProperties"]) is not PdfDictionary properties)
            return new PdfLayerSet([], []);
        var config = r.Resolve(properties["D"]) as PdfDictionary;
        var hidden = DefaultHidden(properties, config, r);
        var locked = Groups(config?["Locked"], r);

        var layers = new List<PdfLayer>();
        var byNumber = new Dictionary<int, PdfLayer>();
        if (r.Resolve(properties["OCGs"]) is PdfArray groups)
        {
            foreach (var item in groups)
            {
                if (item is not PdfIndirectRef reference || r.Resolve(item) is not PdfDictionary group || byNumber.ContainsKey(reference.ObjectNumber)) continue;
                var layer = new PdfLayer(reference.ObjectNumber, Name(group, r), !hidden.Contains(reference.ObjectNumber),
                    document.IsLayerVisible(reference.ObjectNumber), locked.Contains(reference.ObjectNumber), Intents(group, r));
                layers.Add(layer);
                byNumber[reference.ObjectNumber] = layer;
            }
        }
        var panel = config != null && r.Resolve(config["Order"]) is PdfArray order ? Panel(order, byNumber, r, 0) : [];
        return new PdfLayerSet(layers, panel);
    }

    /// <summary>Adds a layer, at the end of the layer panel, and returns its object number.</summary>
    /// <param name="update">The update to write to.</param>
    /// <param name="name">The name the layer panel shows.</param>
    /// <param name="visibleByDefault">False hides it in the default configuration.</param>
    public static int Add(PdfUpdate update, string name, bool visibleByDefault = true)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentException.ThrowIfNullOrEmpty(name);
        int number = update.Add(new PdfDictionary(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("OCG"),
            ["Name"] = PdfObjectWriter.TextString(name),
        }));
        var reference = new PdfIndirectRef(number);
        var (properties, config) = Properties(update);
        properties["OCGs"] = Append(properties.GetValueOrDefault("OCGs"), reference, update);
        // The layer panel lists only what /Order names: the new layer goes last.
        config["Order"] = Append(config.GetValueOrDefault("Order"), reference, update);
        if (!visibleByDefault) config["OFF"] = Append(config.GetValueOrDefault("OFF"), reference, update);
        Save(update, properties, config);
        return number;
    }

    /// <summary>Renames a layer.</summary>
    public static void Rename(PdfUpdate update, int layer, string name)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentException.ThrowIfNullOrEmpty(name);
        update.Set(layer, PdfUpdate.With(Group(update, layer), ("Name", PdfObjectWriter.TextString(name))));
    }

    /// <summary>Sets whether a layer shows when the document is opened (the default configuration's /ON and /OFF).</summary>
    public static void SetDefaultVisibility(PdfUpdate update, int layer, bool visible)
    {
        ArgumentNullException.ThrowIfNull(update);
        Group(update, layer);
        var (properties, config) = Properties(update);
        var reference = new PdfIndirectRef(layer);
        config["OFF"] = Without(config.GetValueOrDefault("OFF"), layer, update);
        config["ON"] = Without(config.GetValueOrDefault("ON"), layer, update);
        bool hiddenByBase = config.TryGetValue("BaseState", out var b) && update.Resolve(b) is PdfName { Value: "OFF" };
        if (!visible && !hiddenByBase) config["OFF"] = Append(config["OFF"], reference, update);
        if (visible && hiddenByBase) config["ON"] = Append(config["ON"], reference, update);
        foreach (var key in new[] { "ON", "OFF" })
            if (config[key] is PdfArray { Count: 0 }) config.Remove(key);
        Save(update, properties, config);
    }

    /// <summary>
    /// Draws <paramref name="content"/> (content stream operators, in the page's default user
    /// space) on a page, in a layer: it shows and prints only when the layer does. The content is
    /// a form XObject with the layer as its /OC, drawn after the page's own content.
    /// </summary>
    /// <param name="update">The update to write to.</param>
    /// <param name="pageNumber">The page, starting at 1.</param>
    /// <param name="layer">The layer's object number.</param>
    /// <param name="content">The operators, for example <c>"1 0 0 rg 72 72 200 50 re f"</c>.</param>
    /// <param name="resources">The resources the operators name (fonts, images), or null.</param>
    public static void AddContent(PdfUpdate update, int pageNumber, int layer, string content, PdfDictionary? resources = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(content);
        Group(update, layer);
        if (pageNumber < 1 || pageNumber > update.Document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber), $"Page {pageNumber} is outside the document's {update.Document.PageCount} pages.");
        var node = update.Document.PageTree.Pages[pageNumber - 1];
        var box = node.MediaBox;

        var formEntries = new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = PdfUpdate.Numbers(box.X, box.Y, box.X + box.Width, box.Y + box.Height),
            ["OC"] = new PdfIndirectRef(layer),
        };
        if (resources != null) formEntries["Resources"] = resources;
        var form = update.AddRef(PdfObjectWriter.NewStream(formEntries, Encoding.Latin1.GetBytes(content)));

        var (pageNumberObject, page) = update.Page(pageNumber);
        // The page's resources, as the page tree resolves them (inherited ones included).
        var pageResources = update.Resolve(page["Resources"]) is PdfDictionary own ? own : node.Resources;
        var xobjects = update.Resolve(pageResources["XObject"]) is PdfDictionary x ? new Dictionary<string, PdfObject>(x.Entries) : new Dictionary<string, PdfObject>();
        string name = "Layer" + layer.ToString(CultureInfo.InvariantCulture);
        for (int i = 1; xobjects.ContainsKey(name); i++) name = $"Layer{layer}_{i}";
        xobjects[name] = form;
        var newResources = PdfUpdate.With(pageResources, ("XObject", new PdfDictionary(xobjects)));

        // The page's content is wrapped in q ... Q, so a state it leaves behind does not move the layer's content.
        var contents = new List<PdfObject>();
        switch (page["Contents"])
        {
            case PdfArray array: contents.AddRange(array.Items); break;
            case { } single when update.Resolve(single) is PdfArray indirectArray: contents.AddRange(indirectArray.Items); break;
            case { } single: contents.Add(single); break;
        }
        if (contents.Count > 0)
            contents.Insert(0, update.AddRef(PdfObjectWriter.NewStream(new Dictionary<string, PdfObject>(), "q\n"u8.ToArray())));
        contents.Add(update.AddRef(PdfObjectWriter.NewStream(new Dictionary<string, PdfObject>(),
            Encoding.ASCII.GetBytes((contents.Count > 0 ? "Q\n" : "") + $"q /{name} Do Q\n"))));
        update.Set(pageNumberObject, PdfUpdate.With(page, ("Resources", newResources), ("Contents", new PdfArray(contents))));
    }

    // ------------------------------------------------------------------ helpers

    private static PdfDictionary Group(PdfUpdate update, int layer) =>
        update.Get(layer) is PdfDictionary { } group && group.GetName("Type") == "OCG"
            ? group
            : throw new ArgumentException($"Object {layer} is not a layer (an optional content group).", nameof(layer));

    /// <summary>The /OCProperties and its /D, as editable copies.</summary>
    private static (Dictionary<string, PdfObject> Properties, Dictionary<string, PdfObject> Config) Properties(PdfUpdate update)
    {
        var properties = update.Resolve(update.Catalog["OCProperties"]) is PdfDictionary p ? new Dictionary<string, PdfObject>(p.Entries) : new Dictionary<string, PdfObject>();
        var config = update.Resolve(properties.GetValueOrDefault("D")) is PdfDictionary d ? new Dictionary<string, PdfObject>(d.Entries) : new Dictionary<string, PdfObject>();
        return (properties, config);
    }

    private static void Save(PdfUpdate update, Dictionary<string, PdfObject> properties, Dictionary<string, PdfObject> config)
    {
        // An indirect /D is written in place; otherwise it goes into /OCProperties.
        if (properties.GetValueOrDefault("D") is PdfIndirectRef configRef) update.Set(configRef.ObjectNumber, new PdfDictionary(config));
        else properties["D"] = new PdfDictionary(config);
        if (update.Catalog["OCProperties"] is PdfIndirectRef propertiesRef) update.Set(propertiesRef.ObjectNumber, new PdfDictionary(properties));
        else update.Set(update.RootNumber, PdfUpdate.With(update.Catalog, ("OCProperties", new PdfDictionary(properties))));
    }

    private static PdfArray Append(PdfObject? array, PdfObject item, PdfUpdate update) =>
        new(((update.Resolve(array) as PdfArray)?.Items ?? []).Append(item).ToList());

    private static PdfArray Without(PdfObject? array, int number, PdfUpdate update) =>
        new(((update.Resolve(array) as PdfArray)?.Items ?? []).Where(i => i is not PdfIndirectRef r || r.ObjectNumber != number).ToList());

    private static HashSet<int> Groups(PdfObject? array, PdfObjectResolver r)
    {
        var set = new HashSet<int>();
        if (r.Resolve(array) is PdfArray items)
            foreach (var item in items)
                if (item is PdfIndirectRef reference) set.Add(reference.ObjectNumber);
        return set;
    }

    /// <summary>The groups hidden by default: /BaseState, then /ON and /OFF (8.11.4.3).</summary>
    private static HashSet<int> DefaultHidden(PdfDictionary properties, PdfDictionary? config, PdfObjectResolver r)
    {
        var hidden = config?.GetName("BaseState") == "OFF" ? Groups(properties["OCGs"], r) : new HashSet<int>();
        if (config != null)
        {
            hidden.ExceptWith(Groups(config["ON"], r));
            hidden.UnionWith(Groups(config["OFF"], r));
        }
        return hidden;
    }

    private static string Name(PdfDictionary group, PdfObjectResolver r) =>
        r.Resolve(group["Name"]) is PdfString name ? name.AsDecodedString() : string.Empty;

    private static IReadOnlyList<string> Intents(PdfDictionary group, PdfObjectResolver r) => r.Resolve(group["Intent"]) switch
    {
        PdfName one => [one.Value],
        PdfArray many => many.Select(i => r.Resolve(i)).OfType<PdfName>().Select(n => n.Value).ToList(),
        _ => ["View"],
    };

    /// <summary>The /Order array as a tree: a group, a nested array (the group before it is its parent), or a label and its entries (8.11.4.3).</summary>
    private static List<PdfLayerNode> Panel(PdfArray order, Dictionary<int, PdfLayer> layers, PdfObjectResolver r, int depth)
    {
        var nodes = new List<PdfLayerNode>();
        if (depth > MaxPanelDepth) return nodes;
        for (int i = 0; i < order.Count; i++)
        {
            var item = order[i];
            if (item is PdfIndirectRef reference && layers.TryGetValue(reference.ObjectNumber, out var layer))
            {
                // A nested array right after a group holds that group's children.
                List<PdfLayerNode> children = [];
                if (i + 1 < order.Count && r.Resolve(order[i + 1]) is PdfArray nested && !(nested.Count > 0 && r.Resolve(nested[0]) is PdfString))
                {
                    children = Panel(nested, layers, r, depth + 1);
                    i++;
                }
                nodes.Add(new PdfLayerNode(layer, null, children));
            }
            else if (r.Resolve(item) is PdfArray nested)
            {
                if (nested.Count > 0 && r.Resolve(nested[0]) is PdfString label)
                {
                    var rest = new PdfArray(nested.Items.Skip(1).ToList());
                    nodes.Add(new PdfLayerNode(null, label.AsDecodedString(), Panel(rest, layers, r, depth + 1)));
                }
                else nodes.AddRange(Panel(nested, layers, r, depth + 1));
            }
        }
        return nodes;
    }
}
