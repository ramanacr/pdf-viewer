using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Objects;

namespace PdfEngine.Vector.Create;

/// <summary>A glyph as it is drawn: the font, the bytes that show it, and its advance in 1/1000 em.</summary>
internal readonly record struct FlowGlyph(int Font, byte[] Code, double Advance);

/// <summary>
/// The fonts of a flow document: standard fonts (WinAnsiEncoding, not embedded) and installed fonts
/// embedded as subsets with a ToUnicode map. A character the chosen font lacks is taken from the
/// catalog's fallback fonts, else drawn as "?".
/// </summary>
internal sealed class FlowFonts
{
    private sealed class Font
    {
        public required string ResourceName;
        public required int Number;
        public string? Standard;
        public EmbeddedFontBuilder? Embedded;
        public double Ascent, Descent; // 1/1000 em, descent negative
        public bool Used;
    }

    private static readonly Lazy<Dictionary<int, (byte Code, string Name)>> WinAnsiByCodePoint = new(() =>
    {
        var map = new Dictionary<int, (byte, string)>();
        for (int code = 32; code < 256; code++)
        {
            string? name = FontEncodings.WinAnsi[code];
            if (name == null || GlyphList.ToUnicode(name) is not { Length: > 0 } u) continue;
            int cp = char.ConvertToUtf32(u, 0);
            map.TryAdd(cp, ((byte)code, name));
        }
        map.TryAdd(0xA0, (0x20, "space")); // no-break space is drawn as a space
        return map;
    });

    private readonly PdfDocumentWriter _writer;
    private readonly SystemFontCatalog _catalog;
    private readonly List<Font> _fonts = [];
    private readonly Dictionary<(string Family, bool Bold, bool Italic), object> _sources = new();
    private readonly Dictionary<(object Source, int CodePoint), FlowGlyph> _glyphs = new();
    private List<SystemFontFace>?[] _fallbackFaces = new List<SystemFontFace>?[4];

    public FlowFonts(PdfDocumentWriter writer, SystemFontCatalog catalog)
    {
        _writer = writer;
        _catalog = catalog;
    }

    public string ResourceName(int font) => _fonts[font].ResourceName;
    public int Number(int font) => _fonts[font].Number;
    public double Ascent(int font) => _fonts[font].Ascent;
    public double Descent(int font) => _fonts[font].Descent;
    public bool IsStandard(int font) => _fonts[font].Standard != null;

    /// <summary>The glyph for a code point in a style.</summary>
    public FlowGlyph Glyph(PdfFlowStyle style, int codePoint)
    {
        var source = Source(style);
        if (_glyphs.TryGetValue((source, codePoint), out var known)) return known;
        var glyph = Resolve(source, style, codePoint);
        _glyphs[(source, codePoint)] = glyph;
        return glyph;
    }

    /// <summary>The font that sets the style's line metrics: its primary font.</summary>
    public int PrimaryFont(PdfFlowStyle style) => Source(style) switch
    {
        string standard => StandardFont(standard),
        TrueTypeFontFile file => EmbeddedFont(file),
        _ => throw new InvalidOperationException(),
    };

    private object Source(PdfFlowStyle style)
    {
        var key = (style.FontFamily ?? "Helvetica", style.Bold, style.Italic);
        if (_sources.TryGetValue(key, out var source)) return source;
        source = StandardName(key.Item1, style.Bold, style.Italic) is { } standard
            ? standard
            : (_catalog.FindFamily(key.Item1, style.Bold, style.Italic) is { } face && _catalog.Load(face) is { } file ? file : (object)StandardName("Helvetica", style.Bold, style.Italic)!);
        _sources[key] = source;
        return source;
    }

    /// <summary>The standard font for a family, or null when the family is not a standard one.</summary>
    internal static string? StandardName(string family, bool bold, bool italic)
    {
        string f = family.Trim().ToLowerInvariant();
        if (f is "helvetica" or "sans-serif")
            return "Helvetica" + (bold || italic ? "-" + (bold ? "Bold" : "") + (italic ? "Oblique" : "") : "");
        if (f is "times" or "times-roman" or "serif")
            return bold && italic ? "Times-BoldItalic" : bold ? "Times-Bold" : italic ? "Times-Italic" : "Times-Roman";
        if (f is "courier" or "monospace")
            return "Courier" + (bold || italic ? "-" + (bold ? "Bold" : "") + (italic ? "Oblique" : "") : "");
        return null;
    }

    private FlowGlyph Resolve(object source, PdfFlowStyle style, int codePoint)
    {
        if (source is string standard)
        {
            if (WinAnsiByCodePoint.Value.TryGetValue(codePoint, out var entry))
                return StandardGlyph(standard, entry.Code, entry.Name);
        }
        else if (source is TrueTypeFontFile file && file.GlyphFor(codePoint) is int gid and not 0)
        {
            int font = EmbeddedFont(file);
            return new FlowGlyph(font, _fonts[font].Embedded!.Encode(gid, char.ConvertFromUtf32(codePoint)), file.Advance(gid));
        }

        // A fallback font that has the character.
        int slot = (style.Bold ? 1 : 0) + (style.Italic ? 2 : 0);
        var faces = _fallbackFaces[slot] ??= _catalog.Fallbacks(style.Bold, style.Italic).ToList();
        foreach (var face in faces)
            if (_catalog.MayHaveAsFallback(face, codePoint) && _catalog.Load(face) is { } next && next.GlyphFor(codePoint) is int g and not 0)
            {
                int font = EmbeddedFont(next);
                return new FlowGlyph(font, _fonts[font].Embedded!.Encode(g, char.ConvertFromUtf32(codePoint)), next.Advance(g));
            }

        // Nothing has it: a question mark in the style's font.
        if (source is TrueTypeFontFile primary && primary.GlyphFor('?') is int q and not 0)
        {
            int font = EmbeddedFont(primary);
            return new FlowGlyph(font, _fonts[font].Embedded!.Encode(q, "?"), primary.Advance(q));
        }
        return StandardGlyph(source as string ?? "Helvetica", (byte)'?', "question");
    }

    private FlowGlyph StandardGlyph(string baseFont, byte code, string glyphName)
    {
        int font = StandardFont(baseFont);
        Standard14Fonts.TryGetWidthByName(baseFont, glyphName, out double width);
        return new FlowGlyph(font, [code], width);
    }

    private int StandardFont(string baseFont)
    {
        for (int i = 0; i < _fonts.Count; i++) if (_fonts[i].Standard == baseFont) return i;
        (double ascent, double descent) = baseFont.StartsWith("Times", StringComparison.Ordinal) ? (683, -217)
            : baseFont.StartsWith("Courier", StringComparison.Ordinal) ? (629, -157) : (718, -207);
        _fonts.Add(new Font { ResourceName = "F" + _fonts.Count, Number = _writer.Reserve(), Standard = baseFont, Ascent = ascent, Descent = descent });
        return _fonts.Count - 1;
    }

    private int EmbeddedFont(TrueTypeFontFile file)
    {
        for (int i = 0; i < _fonts.Count; i++) if (ReferenceEquals(_fonts[i].Embedded?.Font, file)) return i;
        string name = "F" + _fonts.Count;
        _fonts.Add(new Font
        {
            ResourceName = name,
            Number = _writer.Reserve(),
            Embedded = new EmbeddedFontBuilder(file, name),
            Ascent = file.Ascender * 1000.0 / file.UnitsPerEm,
            Descent = file.Descender * 1000.0 / file.UnitsPerEm,
        });
        return _fonts.Count - 1;
    }

    /// <summary>Marks a font as drawn on a page.</summary>
    public void Use(int font) => _fonts[font].Used = true;

    /// <summary>Writes the fonts that were drawn; the others become null objects.</summary>
    public void WriteAll()
    {
        foreach (var font in _fonts)
        {
            if (font.Standard != null)
            {
                _writer.Write(font.Number, font.Used
                    ? new PdfDictionary(new Dictionary<string, PdfObject>
                    {
                        ["Type"] = new PdfName("Font"),
                        ["Subtype"] = new PdfName("Type1"),
                        ["BaseFont"] = new PdfName(font.Standard),
                        ["Encoding"] = new PdfName("WinAnsiEncoding"),
                    })
                    : PdfNull.Instance);
                continue;
            }
            var builder = font.Embedded!;
            if (!font.Used || !builder.IsUsed) { _writer.Write(font.Number, PdfNull.Instance); continue; }
            var objects = new Dictionary<int, PdfObject>();
            bool first = true;
            builder.Write(() => { if (first) { first = false; return font.Number; } return _writer.Reserve(); }, objects);
            foreach (var (n, obj) in objects) _writer.Write(n, obj);
        }
    }
}
