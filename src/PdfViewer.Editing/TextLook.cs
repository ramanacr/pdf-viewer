using System;
using System.Collections.Generic;
using PdfEngine.Vector.Editing;

namespace PdfViewer.Editing;

/// <summary>An RGB colour, each component 0..1.</summary>
public readonly record struct TextRgb(double R, double G, double B)
{
    public static readonly TextRgb Black = new(0, 0, 0);

    /// <summary>The first three components of a colour as the engine gives it (black when there are fewer).</summary>
    public static TextRgb From(IReadOnlyList<double>? color) => color is { Count: >= 3 } ? new(color[0], color[1], color[2]) : Black;

    public IReadOnlyList<double> ToList() => new[] { R, G, B };

    /// <summary>The same colour to within a 255th of each component.</summary>
    public bool Matches(TextRgb other) => Math.Abs(R - other.R) < 0.002 && Math.Abs(G - other.G) < 0.002 && Math.Abs(B - other.B) < 0.002;
}

/// <summary>How a character looks: its family (an installed family, or the document font's name when none matches), size in user units, weight, slant and colour.</summary>
public sealed record TextLook(string FontFamily, double Size, bool Bold, bool Italic, TextRgb Color)
{
    /// <summary>A run's look.</summary>
    public static TextLook Of(PdfTextRun run) =>
        new(run.FontFamily ?? run.FontName, run.FontSize, run.Bold, run.Italic, TextRgb.From(run.Color));

    /// <summary>This look with what <paramref name="format"/> sets.</summary>
    public TextLook With(TextFormat format) => new(
        format.FontFamily ?? FontFamily, format.Size ?? Size, format.Bold ?? Bold, format.Italic ?? Italic, format.Color ?? Color);
}

/// <summary>
/// A change of look: what is set replaces a character's look, what is null keeps it. Also used to
/// describe a selection's look, where null means the selection mixes values.
/// </summary>
public sealed record TextFormat(string? FontFamily = null, double? Size = null, bool? Bold = null, bool? Italic = null, TextRgb? Color = null)
{
    public static readonly TextFormat None = new();

    public bool IsEmpty => FontFamily == null && Size == null && Bold == null && Italic == null && Color == null;

    /// <summary>This change followed by <paramref name="later"/>: what the later one sets wins.</summary>
    public TextFormat Then(TextFormat later) => new(
        later.FontFamily ?? FontFamily, later.Size ?? Size, later.Bold ?? Bold, later.Italic ?? Italic, later.Color ?? Color);

    /// <summary>This change without what <paramref name="look"/> already has: empty when it changes nothing about it.</summary>
    public TextFormat Over(TextLook look) => new(
        FontFamily != null && !string.Equals(FontFamily, look.FontFamily, StringComparison.OrdinalIgnoreCase) ? FontFamily : null,
        Size is { } size && Math.Abs(size - look.Size) > 1e-6 ? size : null,
        Bold is { } bold && bold != look.Bold ? bold : null,
        Italic is { } italic && italic != look.Italic ? italic : null,
        Color is { } color && !color.Matches(look.Color) ? color : null);

    /// <summary>The engine's form of this change.</summary>
    public PdfTextStyle ToStyle() => new() { FontFamily = FontFamily, Size = Size, Bold = Bold, Italic = Italic, Color = Color?.ToList() };

    /// <summary>What <paramref name="looks"/> have in common: a field is null where they differ (or there are none).</summary>
    public static TextFormat Common(IEnumerable<TextLook> looks)
    {
        TextFormat? common = null;
        foreach (var look in looks)
        {
            common = common == null
                ? new TextFormat(look.FontFamily, look.Size, look.Bold, look.Italic, look.Color)
                : new TextFormat(
                    string.Equals(common.FontFamily, look.FontFamily, StringComparison.OrdinalIgnoreCase) ? common.FontFamily : null,
                    common.Size is { } s && Math.Abs(s - look.Size) < 1e-6 ? s : null,
                    common.Bold == look.Bold ? look.Bold : null,
                    common.Italic == look.Italic ? look.Italic : null,
                    common.Color is { } c && c.Matches(look.Color) ? c : null);
        }
        return common ?? None;
    }
}
