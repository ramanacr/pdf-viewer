using System.Text;
using System.Text.Json;
using PdfEngine.Vector.Services;

namespace PdfViewer.Web.Engine.Embed;

/// <summary>
/// The form JSON of the embed SDK (0.7): the field list of <c>getFields</c>, and the form data of
/// <c>exportFormData('json')</c> and <c>importFormData</c>: one object, each field's full name to
/// its value, a string, or an array of strings for a list box. Form data from the host page is
/// untrusted: sizes, counts and types are checked here; values are checked by the edit session
/// as the reader's are.
/// </summary>
/// <remarks>
/// A field: <c>{ name, type: "text" | "checkbox" | "radio" | "combobox" | "listbox", value,
/// defaultValue, readOnly, required, pages, options?: [{ value, label }], states?, multiline?,
/// password?, maxLength?, multiSelect?, editable?, tooltip? }</c>; <c>value</c> is an array for a
/// list box, and "Off" for a check box or radio button that is not on.
/// </remarks>
public static class EmbedFormJson
{
    /// <summary>The largest form data importFormData takes (bytes).</summary>
    public const int MaxFormDataBytes = 16 * 1024 * 1024;

    /// <summary>Longest field name taken from the host page.</summary>
    public const int MaxNameLength = 1024;

    /// <summary>Most strings in one list box value.</summary>
    public const int MaxChoices = 1000;

    public enum Format { Xfdf, Fdf, Json }

    public static string TypeName(ViewerFieldType type) => type switch
    {
        ViewerFieldType.CheckBox => "checkbox",
        ViewerFieldType.Radio => "radio",
        ViewerFieldType.ComboBox => "combobox",
        ViewerFieldType.ListBox => "listbox",
        _ => "text",
    };

    /// <summary>The field list for getFields.</summary>
    public static Action<Utf8JsonWriter> Fields(IReadOnlyList<ViewerFieldInfo> fields) => w =>
    {
        w.WriteStartArray();
        foreach (var f in fields)
        {
            w.WriteStartObject();
            w.WriteString("name", f.Name);
            w.WriteString("type", TypeName(f.Type));
            w.WritePropertyName("value");
            WriteValue(w, f);
            w.WriteString("defaultValue", f.DefaultValue);
            w.WriteBoolean("readOnly", f.ReadOnly);
            w.WriteBoolean("required", f.Required);
            w.WriteStartArray("pages");
            foreach (int p in f.Pages) w.WriteNumberValue(p);
            w.WriteEndArray();
            if (f.Type is ViewerFieldType.ComboBox or ViewerFieldType.ListBox)
            {
                w.WriteStartArray("options");
                foreach (var (export, display) in f.Options)
                {
                    w.WriteStartObject();
                    w.WriteString("value", export);
                    w.WriteString("label", display);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (f.Type is ViewerFieldType.CheckBox or ViewerFieldType.Radio)
            {
                w.WriteStartArray("states");
                foreach (string s in f.States) w.WriteStringValue(s);
                w.WriteEndArray();
            }
            if (f.Type == ViewerFieldType.Text)
            {
                w.WriteBoolean("multiline", f.Multiline);
                w.WriteBoolean("password", f.Password);
                if (f.MaxLength > 0) w.WriteNumber("maxLength", f.MaxLength);
            }
            if (f.Type == ViewerFieldType.ListBox) w.WriteBoolean("multiSelect", f.MultiSelect);
            if (f.Type == ViewerFieldType.ComboBox) w.WriteBoolean("editable", f.Editable);
            if (f.Tooltip != null) w.WriteString("tooltip", f.Tooltip);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    };

    /// <summary>The form data as one JSON object, each field's name to its value (exportFormData('json')).</summary>
    public static string Data(IReadOnlyList<ViewerFieldInfo> fields)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in fields)
            {
                if (!seen.Add(f.Name)) continue;
                w.WritePropertyName(f.Name);
                WriteValue(w, f);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteValue(Utf8JsonWriter w, ViewerFieldInfo f)
    {
        if (f.Type == ViewerFieldType.ListBox)
        {
            w.WriteStartArray();
            foreach (string v in f.Values) w.WriteStringValue(v);
            w.WriteEndArray();
        }
        else
        {
            w.WriteStringValue(f.Values.Count > 0 ? f.Values[0] : "");
        }
    }

    /// <summary>The format of form data the host page gave: FDF by its header, XFDF by its first tag, else JSON.</summary>
    public static Format Detect(byte[] data)
    {
        int i = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) i = 3;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        if (data.AsSpan(i).StartsWith("%FDF"u8)) return Format.Fdf;
        if (i < data.Length && data[i] == (byte)'<') return Format.Xfdf;
        if (i < data.Length && data[i] == (byte)'{') return Format.Json;
        throw new FormatException("This is not XFDF, FDF or JSON form data.");
    }

    /// <summary>
    /// The values of form data from the host page, by its format: XFDF and FDF as the engine reads
    /// them, JSON as <see cref="Data"/> writes it. Throws <see cref="FormatException"/> for data
    /// that cannot be read, with a message that names what is wrong (never the data itself).
    /// </summary>
    public static List<(string Name, IReadOnlyList<string> Values)> Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0) throw new FormatException("The form data is empty.");
        if (data.Length > MaxFormDataBytes) throw new FormatException($"The form data is larger than {MaxFormDataBytes / (1024 * 1024)} MB.");
        List<(string Name, IReadOnlyList<string> Values)> values;
        try
        {
            values = Detect(data) switch
            {
                Format.Fdf => PdfFormService.ReadFdf(data),
                Format.Xfdf => PdfFormService.ReadXfdf(data),
                _ => ReadJson(data),
            };
        }
        catch (FormatException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Type names only, never the data.
            throw new FormatException($"The form data cannot be read ({ex.GetType().Name}).");
        }
        if (values.Count > Annotations.ViewerEditSession.MaxFieldChanges)
            throw new FormatException($"The form data has more than {Annotations.ViewerEditSession.MaxFieldChanges} fields.");
        return values;
    }

    private static List<(string Name, IReadOnlyList<string> Values)> ReadJson(byte[] data)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 4 });
        }
        catch (JsonException)
        {
            throw new FormatException("The form data is not valid JSON.");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("JSON form data must be one object, each field's name to its value.");
            return ReadValues(doc.RootElement, "importFormData");
        }
    }

    /// <summary>
    /// An object of field names to values (setFieldValues, JSON form data): each value a string or
    /// an array of strings. Throws <see cref="FormatException"/> naming the field that is wrong.
    /// </summary>
    public static List<(string Name, IReadOnlyList<string> Values)> ReadValues(JsonElement obj, string method)
    {
        var list = new List<(string Name, IReadOnlyList<string> Values)>();
        foreach (var p in obj.EnumerateObject())
        {
            if (list.Count >= Annotations.ViewerEditSession.MaxFieldChanges)
                throw new FormatException($"{method}: at most {Annotations.ViewerEditSession.MaxFieldChanges} fields at once.");
            string name = p.Name;
            if (name.Length is 0 or > MaxNameLength) throw new FormatException($"{method}: a field name must have 1 to {MaxNameLength} characters.");
            string shown = name.Length > 80 ? name[..79] + "…" : name;
            switch (p.Value.ValueKind)
            {
                case JsonValueKind.String:
                    list.Add((name, [p.Value.GetString()!]));
                    break;
                case JsonValueKind.Array when p.Value.GetArrayLength() <= MaxChoices && p.Value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String):
                    list.Add((name, p.Value.EnumerateArray().Select(e => e.GetString()!).ToList()));
                    break;
                default:
                    throw new FormatException($"{method}: the value of \"{shown}\" must be a string, or an array of at most {MaxChoices} strings.");
            }
        }
        return list;
    }
}
