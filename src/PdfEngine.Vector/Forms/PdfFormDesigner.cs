using System.Globalization;
using System.Text;
using PdfEngine.Geometry;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Services;

namespace PdfEngine.Vector.Forms;

/// <summary>One radio button of a new radio group: where it is, and the value the group takes when it is chosen.</summary>
/// <param name="PageNumber">The page, starting at 1.</param>
/// <param name="Rect">The button's rectangle in default user space (points, origin at the bottom left).</param>
/// <param name="ExportValue">The group's value when this button is chosen, for example "Yes" or "Express".</param>
public sealed record PdfNewRadioButton(int PageNumber, PdfRect Rect, string ExportValue);

/// <summary>A form field to create with <see cref="PdfFormDesigner.AddFields"/>.</summary>
public sealed record PdfNewField
{
    /// <summary>The field name. It must be new in the form and must not contain a dot.</summary>
    public required string Name { get; init; }

    /// <summary>Text, CheckBox, RadioGroup, ComboBox, ListBox or Signature.</summary>
    public required PdfFormFieldKind Kind { get; init; }

    /// <summary>The page of the field, starting at 1. Radio groups use <see cref="RadioButtons"/> instead.</summary>
    public int PageNumber { get; init; } = 1;

    /// <summary>The field's rectangle in default user space (points, origin at the bottom left).</summary>
    public PdfRect Rect { get; init; }

    /// <summary>For a radio group: its buttons, at least two.</summary>
    public IReadOnlyList<PdfNewRadioButton>? RadioButtons { get; init; }

    /// <summary>For a combo box or list box: the options, shown and exported as written.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>
    /// The starting value: the text of a text field, the chosen option of a combo or list box, or
    /// the export value of the chosen radio button. Check boxes use <see cref="Checked"/>.
    /// </summary>
    public string? Value { get; init; }

    /// <summary>For a check box: whether it starts checked.</summary>
    public bool Checked { get; init; }

    /// <summary>For a multi-select list box: the options that start selected.</summary>
    public IReadOnlyList<string>? Selections { get; init; }

    /// <summary>The text a reader shows when the pointer is over the field (/TU), also read by screen readers.</summary>
    public string? Tooltip { get; init; }

    public bool ReadOnly { get; init; }
    public bool Required { get; init; }
    /// <summary>Text field: several lines.</summary>
    public bool Multiline { get; init; }
    /// <summary>Text field: the text is shown as asterisks.</summary>
    public bool Password { get; init; }
    /// <summary>Combo box: the user can type a value that is not an option.</summary>
    public bool Editable { get; init; }
    /// <summary>List box: more than one option can be selected.</summary>
    public bool MultiSelect { get; init; }
    /// <summary>Text field: the most characters; 0 for no limit.</summary>
    public int MaxLength { get; init; }

    /// <summary>The font size in points; 0 fits the text to the field.</summary>
    public double FontSize { get; init; }
    /// <summary>Text alignment: 0 left, 1 centre, 2 right.</summary>
    public int Alignment { get; init; }
    /// <summary>Text colour as RGB from 0 to 1; null is black.</summary>
    public double[]? TextColor { get; init; }
    /// <summary>Border colour as RGB from 0 to 1; null draws no border. Default: black.</summary>
    public double[]? BorderColor { get; init; } = [0, 0, 0];
    /// <summary>Background colour as RGB from 0 to 1; null leaves the page visible. Default: none.</summary>
    public double[]? BackgroundColor { get; init; }
    /// <summary>The border width in points. Default: 1.</summary>
    public double BorderWidth { get; init; } = 1;
}

/// <summary>
/// Creates AcroForm fields (ISO 32000-2 12.7): text fields, check boxes, radio groups, combo boxes,
/// list boxes and signature fields, each with its widget on the page and appearance streams for its
/// states, so every reader shows it the same without /NeedAppearances. The form is created when the
/// document has none. Fill the fields afterwards with <see cref="PdfFormFiller"/>.
/// </summary>
public static class PdfFormDesigner
{
    private const int ReadOnlyFlag = 1, RequiredFlag = 1 << 1, MultilineFlag = 1 << 12, PasswordFlag = 1 << 13,
        NoToggleToOffFlag = 1 << 14, RadioFlag = 1 << 15, ComboFlag = 1 << 17, EditFlag = 1 << 18, MultiSelectFlag = 1 << 21;

    /// <summary>Adds the fields to the form in <paramref name="update"/>. Use it in <see cref="PdfEditableDocument.Apply"/>.</summary>
    /// <example>
    /// <code>
    /// doc.Apply(u => PdfFormDesigner.AddFields(u, new[]
    /// {
    ///     new PdfNewField { Name = "name", Kind = PdfFormFieldKind.Text, Rect = new PdfRect(72, 700, 200, 20), Tooltip = "Full name" },
    ///     new PdfNewField { Name = "agree", Kind = PdfFormFieldKind.CheckBox, Rect = new PdfRect(72, 670, 14, 14) },
    /// }));
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">A name is empty, has a dot, or is already used; a field is not complete.</exception>
    /// <exception cref="NotSupportedException">The kind is <see cref="PdfFormFieldKind.PushButton"/>.</exception>
    public static void AddFields(PdfUpdate update, IEnumerable<PdfNewField> fields)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(fields);
        var list = fields.ToList();
        if (list.Count == 0) return;

        var r = update.Resolver;
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (PdfAcroForm.Read(update.Document) is { } existing)
            foreach (var f in existing.Fields) used.Add(f.FullName.Split('.')[0]);
        foreach (var field in list) Validate(update, field, used);

        // The form dictionary as an indirect object of this update, with Helvetica and ZapfDingbats in /DR.
        var catalog = update.Catalog;
        int formNumber;
        PdfDictionary form;
        if (catalog["AcroForm"] is PdfIndirectRef formRef && update.Get(formRef.ObjectNumber) is PdfDictionary indirect)
        {
            formNumber = formRef.ObjectNumber;
            form = indirect;
        }
        else
        {
            form = r.Resolve(catalog["AcroForm"]) as PdfDictionary ?? new PdfDictionary(new Dictionary<string, PdfObject>());
            formNumber = update.Add(form);
            update.Set(update.RootNumber, PdfUpdate.With(catalog, ("AcroForm", new PdfIndirectRef(formNumber))));
        }
        var dr = r.Resolve(form["DR"]) is PdfDictionary oldDr ? new Dictionary<string, PdfObject>(oldDr.Entries) : new Dictionary<string, PdfObject>();
        var fonts = r.Resolve(dr.GetValueOrDefault("Font")) is PdfDictionary oldFonts ? new Dictionary<string, PdfObject>(oldFonts.Entries) : new Dictionary<string, PdfObject>();
        fonts.TryAdd("Helv", StandardFont("Helvetica", "WinAnsiEncoding"));
        fonts.TryAdd("ZaDb", StandardFont("ZapfDingbats", null));
        dr["Font"] = new PdfDictionary(fonts);
        var drDict = new PdfDictionary(dr);
        string formDa = r.Resolve(form["DA"]) is PdfString daString ? daString.AsDecodedString() : "/Helv 0 Tf 0 g";
        var drawing = PdfAcroForm.ForAppearances(drDict, formDa);

        var fieldRefs = new List<PdfObject>();
        foreach (var field in list)
            fieldRefs.Add(field.Kind == PdfFormFieldKind.RadioGroup ? AddRadioGroup(update, field, drawing) : AddField(update, field, drawing));

        // Fields: the existing array (in place when it is an indirect object) and the new ones.
        var formEntries = new Dictionary<string, PdfObject>(form.Entries) { ["DR"] = drDict };
        formEntries.TryAdd("DA", new PdfString(Encoding.Latin1.GetBytes(formDa)));
        if (form["Fields"] is PdfIndirectRef fieldsRef && update.Get(fieldsRef.ObjectNumber) is PdfArray fieldsArray)
            update.Set(fieldsRef.ObjectNumber, new PdfArray(fieldsArray.Items.Concat(fieldRefs).ToList()));
        else
            formEntries["Fields"] = new PdfArray(((r.Resolve(form["Fields"]) as PdfArray)?.Items ?? []).Concat(fieldRefs).ToList());
        update.Set(formNumber, new PdfDictionary(formEntries));
    }

    private static void Validate(PdfUpdate update, PdfNewField field, HashSet<string> used)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (string.IsNullOrWhiteSpace(field.Name) || field.Name.Contains('.'))
            throw new ArgumentException($"'{field.Name}' is not a usable field name: it is empty or has a dot.", nameof(field));
        if (!used.Add(field.Name))
            throw new ArgumentException($"The form already has a field named '{field.Name}'.", nameof(field));
        if (field.Kind == PdfFormFieldKind.PushButton)
            throw new NotSupportedException("Push buttons are not created here: a button without an action does nothing.");
        if (field.Kind == PdfFormFieldKind.RadioGroup)
        {
            if (field.RadioButtons is not { Count: >= 2 } buttons)
                throw new ArgumentException($"Radio group '{field.Name}' needs at least two buttons.", nameof(field));
            if (buttons.Any(b => string.IsNullOrEmpty(b.ExportValue) || b.ExportValue == "Off"))
                throw new ArgumentException($"Each button of '{field.Name}' needs an export value other than 'Off'.", nameof(field));
            foreach (var b in buttons) CheckPlace(update, field.Name, b.PageNumber, b.Rect);
            if (field.Value != null && buttons.All(b => b.ExportValue != field.Value))
                throw new ArgumentException($"'{field.Value}' is not a button of '{field.Name}'.", nameof(field));
        }
        else
        {
            CheckPlace(update, field.Name, field.PageNumber, field.Rect);
        }
        if (field.Kind is PdfFormFieldKind.ComboBox or PdfFormFieldKind.ListBox && field.Options is not { Count: > 0 })
            throw new ArgumentException($"'{field.Name}' needs options.", nameof(field));
        if (field.Alignment is < 0 or > 2) throw new ArgumentException("Alignment is 0 (left), 1 (centre) or 2 (right).", nameof(field));
        if (field.FontSize < 0 || field.MaxLength < 0 || field.BorderWidth < 0) throw new ArgumentException($"'{field.Name}' has a negative size.", nameof(field));
        foreach (var colour in new[] { field.TextColor, field.BorderColor, field.BackgroundColor })
            if (colour != null && (colour.Length != 3 || colour.Any(c => !(c >= 0 && c <= 1))))
                throw new ArgumentException($"A colour of '{field.Name}' is not three numbers from 0 to 1.", nameof(field));
    }

    private static void CheckPlace(PdfUpdate update, string name, int page, PdfRect rect)
    {
        if (page < 1 || page > update.Document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(page), $"Field '{name}' is on page {page}; the document has {update.Document.PageCount}.");
        if (!(rect.Width > 0 && rect.Height > 0) || !double.IsFinite(rect.X) || !double.IsFinite(rect.Y))
            throw new ArgumentException($"Field '{name}' needs a rectangle with a width and a height.", nameof(name));
    }

    /// <summary>A field that is also its only widget (all kinds but radio groups).</summary>
    private static PdfIndirectRef AddField(PdfUpdate update, PdfNewField field, PdfAcroForm drawing)
    {
        int number = update.Add(PdfNull.Instance);
        var entries = Widget(update, field, field.PageNumber, field.Rect);
        entries["T"] = PdfObjectWriter.TextString(field.Name);
        if (field.Tooltip is { Length: > 0 } tip) entries["TU"] = PdfObjectWriter.TextString(tip);
        int flags = (field.ReadOnly ? ReadOnlyFlag : 0) | (field.Required ? RequiredFlag : 0);
        string value = field.Value ?? string.Empty;
        var selections = field.Selections ?? (field.Value != null ? new[] { field.Value } : Array.Empty<string>());

        switch (field.Kind)
        {
            case PdfFormFieldKind.Text:
                entries["FT"] = new PdfName("Tx");
                flags |= (field.Multiline ? MultilineFlag : 0) | (field.Password ? PasswordFlag : 0);
                if (field.MaxLength > 0) entries["MaxLen"] = new PdfInteger(field.MaxLength);
                if (field.MaxLength > 0 && value.Length > field.MaxLength) value = value[..field.MaxLength];
                if (value.Length > 0) entries["V"] = entries["DV"] = PdfObjectWriter.TextString(value);
                TextEntries(entries, field);
                break;
            case PdfFormFieldKind.ComboBox:
            case PdfFormFieldKind.ListBox:
                entries["FT"] = new PdfName("Ch");
                entries["Opt"] = new PdfArray(field.Options!.Select(o => (PdfObject)PdfObjectWriter.TextString(o)).ToList());
                if (field.Kind == PdfFormFieldKind.ComboBox)
                {
                    flags |= ComboFlag | (field.Editable ? EditFlag : 0);
                    if (value.Length > 0) entries["V"] = entries["DV"] = PdfObjectWriter.TextString(value);
                }
                else
                {
                    flags |= field.MultiSelect ? MultiSelectFlag : 0;
                    var chosen = selections.Where(s => field.Options!.Contains(s)).ToList();
                    if (!field.MultiSelect && chosen.Count > 1) chosen = chosen.Take(1).ToList();
                    if (chosen.Count > 0)
                    {
                        entries["V"] = chosen.Count == 1 ? PdfObjectWriter.TextString(chosen[0])
                            : new PdfArray(chosen.Select(s => (PdfObject)PdfObjectWriter.TextString(s)).ToList());
                        entries["I"] = new PdfArray(chosen.Select(s => (PdfObject)new PdfInteger(field.Options!.ToList().IndexOf(s))).OrderBy(i => ((PdfInteger)i).Value).ToList());
                    }
                    selections = chosen;
                }
                TextEntries(entries, field);
                break;
            case PdfFormFieldKind.CheckBox:
                entries["FT"] = new PdfName("Btn");
                entries["V"] = entries["AS"] = new PdfName(field.Checked ? "Yes" : "Off");
                entries["MK"] = WithCaption(entries["MK"], "4");
                break;
            case PdfFormFieldKind.Signature:
                entries["FT"] = new PdfName("Sig");
                break;
            default:
                throw new NotSupportedException($"Fields of kind {field.Kind} are not created here.");
        }
        if (flags != 0) entries["Ff"] = new PdfInteger(flags);

        // Appearances, drawn by the form filler's own code.
        var widget = new PdfFormWidget(number, field.PageNumber, field.Rect, field.Kind == PdfFormFieldKind.CheckBox ? "Yes" : null,
            null, false, 0, field.BackgroundColor, field.BorderColor, field.BorderColor != null ? field.BorderWidth : 0);
        var model = Model(field, number, flags, value, selections, widget, entries);
        if (field.Kind == PdfFormFieldKind.CheckBox)
        {
            entries["AP"] = Appearances(update, drawing, model, widget, ("Yes", "Yes"), ("Off", "Off"));
        }
        else
        {
            var normal = field.Kind == PdfFormFieldKind.Signature ? FrameOnly(widget) : PdfFormFiller.GenerateAppearance(drawing, model, widget, update.Resolver, hasAppearance: false);
            if (normal != null)
                entries["AP"] = new PdfDictionary(new Dictionary<string, PdfObject> { ["N"] = update.AddRef(normal) });
        }

        update.Set(number, new PdfDictionary(entries));
        AddToPage(update, field.PageNumber, number);
        return new PdfIndirectRef(number);
    }

    private static PdfIndirectRef AddRadioGroup(PdfUpdate update, PdfNewField field, PdfAcroForm drawing)
    {
        int parent = update.Add(PdfNull.Instance);
        int flags = RadioFlag | NoToggleToOffFlag | (field.ReadOnly ? ReadOnlyFlag : 0) | (field.Required ? RequiredFlag : 0);
        string chosen = field.Value ?? "Off";
        var kids = new List<PdfObject>();
        foreach (var button in field.RadioButtons!)
        {
            int number = update.Add(PdfNull.Instance);
            var entries = Widget(update, field, button.PageNumber, button.Rect);
            entries["Parent"] = new PdfIndirectRef(parent);
            entries["AS"] = new PdfName(button.ExportValue == chosen ? chosen : "Off");
            entries["MK"] = WithCaption(entries["MK"], "l");
            var widget = new PdfFormWidget(number, button.PageNumber, button.Rect, button.ExportValue, null, false, 0,
                field.BackgroundColor, field.BorderColor, field.BorderColor != null ? field.BorderWidth : 0);
            var model = Model(field, parent, flags, chosen, [], widget, entries);
            entries["AP"] = Appearances(update, drawing, model, widget, (button.ExportValue, button.ExportValue), ("Off", "Off"));
            update.Set(number, new PdfDictionary(entries));
            AddToPage(update, button.PageNumber, number);
            kids.Add(new PdfIndirectRef(number));
        }
        var group = new Dictionary<string, PdfObject>
        {
            ["FT"] = new PdfName("Btn"),
            ["T"] = PdfObjectWriter.TextString(field.Name),
            ["Ff"] = new PdfInteger(flags),
            ["V"] = new PdfName(chosen),
            ["Kids"] = new PdfArray(kids),
        };
        if (field.Tooltip is { Length: > 0 } tip) group["TU"] = PdfObjectWriter.TextString(tip);
        update.Set(parent, new PdfDictionary(group));
        return new PdfIndirectRef(parent);
    }

    /// <summary>The widget annotation's own entries.</summary>
    private static Dictionary<string, PdfObject> Widget(PdfUpdate update, PdfNewField field, int page, PdfRect rect)
    {
        var mk = new Dictionary<string, PdfObject>();
        if (field.BorderColor != null) mk["BC"] = PdfUpdate.Numbers(field.BorderColor);
        if (field.BackgroundColor != null) mk["BG"] = PdfUpdate.Numbers(field.BackgroundColor);
        var entries = new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Widget"),
            ["Rect"] = PdfUpdate.Numbers(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height),
            ["P"] = new PdfIndirectRef(update.Page(page).Number),
            ["F"] = new PdfInteger(4), // Print
            ["MK"] = new PdfDictionary(mk),
        };
        if (field.BorderColor != null)
            entries["BS"] = new PdfDictionary(new Dictionary<string, PdfObject> { ["W"] = PdfUpdate.Numbers(field.BorderWidth)[0], ["S"] = new PdfName("S") });
        return entries;
    }

    private static PdfDictionary WithCaption(PdfObject mk, string caption) =>
        PdfUpdate.With((PdfDictionary)mk, ("CA", PdfObjectWriter.TextString(caption)));

    /// <summary>/DA and /Q of a text or choice field.</summary>
    private static void TextEntries(Dictionary<string, PdfObject> entries, PdfNewField field)
    {
        string colour = field.TextColor is { } c
            ? string.Create(CultureInfo.InvariantCulture, $"{c[0]:0.###} {c[1]:0.###} {c[2]:0.###} rg")
            : "0 g";
        entries["DA"] = new PdfString(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"/Helv {field.FontSize:0.##} Tf {colour}")));
        if (field.Alignment != 0) entries["Q"] = new PdfInteger(field.Alignment);
    }

    private static PdfFormField Model(PdfNewField field, int number, int flags, string value, IReadOnlyList<string> selections,
        PdfFormWidget widget, Dictionary<string, PdfObject> entries) => new()
    {
        FullName = field.Name,
        Kind = field.Kind,
        ObjectNumber = number,
        Flags = flags,
        Value = field.Kind == PdfFormFieldKind.CheckBox ? (field.Checked ? "Yes" : "Off") : value,
        Values = selections,
        Options = (field.Options ?? []).Select(o => (o, o)).ToList(),
        MaxLength = field.MaxLength,
        Quadding = field.Alignment,
        DefaultAppearance = entries.TryGetValue("DA", out var da) && da is PdfString s ? s.AsDecodedString() : null,
        Widgets = [widget],
    };

    /// <summary>/AP /N with one stream per state: the "on" state (a check or a dot) and Off.</summary>
    private static PdfDictionary Appearances(PdfUpdate update, PdfAcroForm drawing, PdfFormField model, PdfFormWidget widget,
        (string State, string Value) on, (string State, string Value) off)
    {
        var states = new Dictionary<string, PdfObject>();
        foreach (var (state, value) in new[] { on, off })
        {
            var stateModel = new PdfFormField
            {
                FullName = model.FullName, Kind = model.Kind, ObjectNumber = model.ObjectNumber, Flags = model.Flags,
                Value = value, Widgets = model.Widgets,
            };
            var stream = PdfFormFiller.GenerateAppearance(drawing, stateModel, widget with { AppearanceState = value }, update.Resolver, hasAppearance: false)
                ?? FrameOnly(widget);
            states[state] = update.AddRef(stream);
        }
        return new PdfDictionary(new Dictionary<string, PdfObject> { ["N"] = new PdfDictionary(states) });
    }

    /// <summary>The background and border alone (a signature field before it is signed).</summary>
    private static PdfStream FrameOnly(PdfFormWidget widget)
    {
        var content = new StringBuilder();
        PdfFormFiller.Frame(content, widget, widget.Rect.Width, widget.Rect.Height);
        return PdfObjectWriter.NewStream(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = PdfUpdate.Numbers(0, 0, widget.Rect.Width, widget.Rect.Height),
        }, Encoding.Latin1.GetBytes(content.ToString()));
    }

    private static PdfDictionary StandardFont(string baseFont, string? encoding)
    {
        var entries = new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName(baseFont),
        };
        if (encoding != null) entries["Encoding"] = new PdfName(encoding);
        return new PdfDictionary(entries);
    }

    /// <summary>Adds a widget to the page's /Annots (in place when /Annots is an indirect array).</summary>
    private static void AddToPage(PdfUpdate update, int pageNumber, int widget)
    {
        var (number, page) = update.Page(pageNumber);
        var reference = new PdfIndirectRef(widget);
        if (page["Annots"] is PdfIndirectRef annotsRef && update.Get(annotsRef.ObjectNumber) is PdfArray shared)
        {
            update.Set(annotsRef.ObjectNumber, new PdfArray(shared.Items.Append(reference).ToList()));
            return;
        }
        var items = (update.Resolve(page["Annots"]) as PdfArray)?.Items ?? [];
        update.Set(number, PdfUpdate.With(page, ("Annots", new PdfArray(items.Append(reference).ToList()))));
    }
}
