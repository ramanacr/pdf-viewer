using System;
using System.Collections.Generic;
using PdfEngine.Geometry;
using PdfEngine.Vector.Fonts;

namespace PdfEngine.Vector.Editing;

/// <summary>A paragraph (or line) of the page's text that can be edited, moved or deleted.</summary>
/// <param name="Bounds">In default user space (points, y up, before /Rotate).</param>
/// <param name="FontSize">The em height in user units.</param>
/// <param name="FontFamily">An installed family that looks like the font (for showing the text while it is edited), when there is one.</param>
/// <param name="Color">Fill colour as RGB, 0..1.</param>
/// <param name="AngleDegrees">Direction of the baseline in user space, counter-clockwise from +x.</param>
/// <remarks>The look fields (<paramref name="FontName"/> to <paramref name="Color"/>) are those of the paragraph's first character; <see cref="Runs"/> has the look of every character.</remarks>
public sealed record PdfEditableText(
    int Id, string Text, PdfRect Bounds, IReadOnlyList<PdfRect> LineBounds, string FontName, string? FontFamily, double FontSize,
    bool Bold, bool Italic, IReadOnlyList<double> Color, PdfTextAlignment Alignment, double AngleDegrees, double LineSpacing, bool Vertical = false)
{
    /// <summary>
    /// <see cref="Text"/> as runs of one look each, in order and covering all of it: consecutive
    /// characters drawn in the same font, size, weight, slant and colour. A space or line break is
    /// part of the run before it.
    /// </summary>
    public IReadOnlyList<PdfTextRun> Runs { get; init; } = Array.Empty<PdfTextRun>();
}

/// <summary>Characters <paramref name="Start"/> to <paramref name="Start"/> + <paramref name="Length"/> of a paragraph's text, all drawn with one look.</summary>
/// <param name="FontName">The font's name in the document (without a subset prefix).</param>
/// <param name="FontFamily">An installed family that looks like the font, when there is one (as <see cref="PdfEditableText.FontFamily"/>).</param>
/// <param name="FontSize">The em height in user units.</param>
/// <param name="Color">Fill colour as RGB, 0..1.</param>
public sealed record PdfTextRun(int Start, int Length, string FontName, string? FontFamily, double FontSize, bool Bold, bool Italic, IReadOnlyList<double> Color);

/// <summary>
/// A look to give characters, for <see cref="PdfFormatText"/> and <see cref="PdfReplaceText.Styles"/>.
/// What is null stays as each character has it. A weight, slant or family the document's font for a
/// character does not have is written in the matching installed font, embedded as a subset.
/// </summary>
public sealed record PdfTextStyle
{
    /// <summary>An installed font family, such as "Arial".</summary>
    public string? FontFamily { get; init; }
    /// <summary>The em height in user units (as <see cref="PdfTextRun.FontSize"/>).</summary>
    public double? Size { get; init; }
    /// <summary>A bold face (true) or a regular weight (false).</summary>
    public bool? Bold { get; init; }
    /// <summary>An italic face (true) or an upright one (false).</summary>
    public bool? Italic { get; init; }
    /// <summary>Fill colour as RGB, 0..1.</summary>
    public IReadOnlyList<double>? Color { get; init; }
}

/// <summary>Characters <paramref name="Start"/> to <paramref name="Start"/> + <paramref name="Length"/> of a text, to be given <paramref name="Style"/>.</summary>
public sealed record PdfStyledRange(int Start, int Length, PdfTextStyle Style);

/// <summary>An image the page draws, that can be moved, resized, replaced or deleted.</summary>
/// <param name="Placement">The image's unit square to user space.</param>
public sealed record PdfEditableImage(int Id, PdfRect Bounds, PdfMatrix Placement, int PixelWidth, int PixelHeight);

/// <summary>What of a page can be edited.</summary>
public sealed record PdfEditablePage(int PageNumber, IReadOnlyList<PdfEditableText> Texts, IReadOnlyList<PdfEditableImage> Images);

public enum PdfEditTarget { Text, Image }

/// <summary>A change to a page's content.</summary>
public abstract record PdfContentEdit(int PageNumber);

/// <summary>
/// A paragraph's text replaced; it reflows within its width, keeping its fonts, sizes and colours.
/// A <see cref="PdfContentEditor.ParagraphSeparator"/> in <see cref="NewText"/> ends a paragraph: the text
/// after it starts a new paragraph below, in the same look, width and alignment, a paragraph's spacing
/// further down (the document's own spacing between paragraphs where it has one, else a blank line).
/// </summary>
public sealed record PdfReplaceText(int PageNumber, int TextId, string NewText) : PdfContentEdit(PageNumber)
{
    /// <summary>
    /// New looks for ranges of <see cref="NewText"/> (offsets in it), applied in order: their
    /// characters take the style given over the look they would have had. Null: none.
    /// </summary>
    public IReadOnlyList<PdfStyledRange>? Styles { get; init; }

    /// <summary>
    /// A new alignment for the paragraph: every line is laid out again in it, within the paragraph's
    /// width (from its left edge: a first-line indent is not kept). A one-line paragraph has no width
    /// of its own, so its alignment only decides which way it grows. Null: the paragraph's own.
    /// </summary>
    public PdfTextAlignment? Alignment { get; init; }

    /// <summary>
    /// Paragraphs (ids from <see cref="PdfContentEditor.Read"/>, in order) joined onto this one: their
    /// text is taken to follow this paragraph's, each after a <see cref="PdfContentEditor.ParagraphSeparator"/>,
    /// so <see cref="NewText"/> without the separators is the paragraphs joined. Their characters keep
    /// their looks, are laid out again in this paragraph's frame (its position, width, alignment and line
    /// spacing), and are taken out of where they were. They must run the same way as this paragraph.
    /// Null: none.
    /// </summary>
    public IReadOnlyList<int>? Joins { get; init; }
}

/// <summary>
/// A new look for characters <paramref name="Start"/> to <paramref name="Start"/> + <paramref name="Length"/>
/// of a paragraph's <see cref="PdfEditableText.Text"/>: the same text, re-laid within the paragraph
/// as a <see cref="PdfReplaceText"/> of its own text with that range styled.
/// </summary>
public sealed record PdfFormatText(int PageNumber, int TextId, int Start, int Length, PdfTextStyle Style) : PdfContentEdit(PageNumber);

/// <summary>A paragraph or image moved, resized or turned: <paramref name="Transform"/> maps its current user-space position to the new one.</summary>
public sealed record PdfTransformContent(int PageNumber, PdfEditTarget Target, int Id, PdfMatrix Transform) : PdfContentEdit(PageNumber);

public sealed record PdfDeleteContent(int PageNumber, PdfEditTarget Target, int Id) : PdfContentEdit(PageNumber);

/// <summary>An image replaced by another, fitted into the same place (keeping the new image's proportions).</summary>
public sealed record PdfReplaceImage(int PageNumber, int ImageId, PdfImageContent Image) : PdfContentEdit(PageNumber);

/// <summary>New text: lines separated by '\n', the first line's baseline starting at <paramref name="Baseline"/> (user space).</summary>
public sealed record PdfAddText(int PageNumber, PdfPoint Baseline, string Text, PdfTextFormat Format) : PdfContentEdit(PageNumber);

/// <summary>A new image filling <paramref name="Bounds"/> (user space), turned by <paramref name="AngleDegrees"/> about its centre.</summary>
public sealed record PdfAddImage(int PageNumber, PdfRect Bounds, PdfImageContent Image, double AngleDegrees = 0) : PdfContentEdit(PageNumber);

/// <summary>How new text looks. Colour components are 0..1; the angle is the baseline's direction in user space.</summary>
public sealed record PdfTextFormat(string FontFamily, double Size, bool Bold = false, bool Italic = false,
    double Red = 0, double Green = 0, double Blue = 0, double AngleDegrees = 0);

public enum PdfImageEncoding
{
    /// <summary>A baseline or progressive JPEG with 1 (gray) or 3 (RGB) components, embedded as it is.</summary>
    Jpeg,
    /// <summary>8-bit samples, 3 per pixel.</summary>
    Rgb,
    /// <summary>8-bit samples, 1 per pixel.</summary>
    Gray,
}

/// <summary>Image data to place on a page. <paramref name="Alpha"/>: optional 8-bit opacity per pixel.</summary>
public sealed record PdfImageContent(int Width, int Height, byte[] Data, PdfImageEncoding Encoding, byte[]? Alpha = null, int Components = 3);

/// <summary>
/// Which runs of half-width digits typed into a vertical column are set as tate-chu-yoko (upright,
/// side by side in one em of the column, JIS X 4051 and W3C JLREQ); longer runs are turned sideways.
/// </summary>
public enum PdfTateChuYoko
{
    /// <summary>None: digits are turned sideways like other Latin text.</summary>
    Off,
    /// <summary>Runs of one or two digits (and "!!", "!?", "?!", "??") between characters that are not Latin.</summary>
    TwoDigits,
    /// <summary>Likewise, runs of up to three digits.</summary>
    UpToThree,
}

/// <summary>
/// An edited paragraph laid out as <see cref="PdfContentEditor.Apply"/> would write it
/// (<see cref="PdfContentEditor.Preview(PdfEngine.Vector.Document.PdfVectorDocument, PdfReplaceText, PdfContentEditOptions?)"/>): its lines and a caret stop for every position in its text,
/// so an editor can draw the caret and the selection on the page and hit-test clicks. All points are in
/// default user space. "Along" a line is the direction of writing (down a column in vertical text) and
/// "up" is across it: the ascent side of the baseline (a column's right side, from its centre line).
/// </summary>
public sealed class PdfTextPreview
{
    /// <summary>The text as laid out (line breaks as '\n', tabs as spaces, Unicode composed): what the indexes count.</summary>
    public required string Text { get; init; }
    /// <summary>The paragraph's lines in order, the ones the edit leaves as they are included.</summary>
    public IReadOnlyList<PdfPreviewLine> Lines { get; init; } = Array.Empty<PdfPreviewLine>();
    /// <summary>One for every caret position, 0 to <see cref="Text"/>.Length, in order.</summary>
    public IReadOnlyList<PdfCaretStop> Carets { get; init; } = Array.Empty<PdfCaretStop>();
    /// <summary>The laid-out paragraph: its lines' boxes together.</summary>
    public PdfRect Bounds { get; init; }
    /// <summary>The paragraph now reaches past where its last line used to end (below it, or beyond the last column).</summary>
    public bool Overflows { get; init; }
    /// <summary>What <see cref="PdfContentEditor.Apply"/> would warn about (characters no font has).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>A line of a <see cref="PdfTextPreview"/>: characters <paramref name="Start"/> to <paramref name="Start"/> + <paramref name="Length"/> of its text (the space it wraps after, or the line break after it, not included).</summary>
/// <param name="BaselineStart">Where the line's baseline (a column's centre line) starts, at its first edge along the line.</param>
/// <param name="BaselineEnd">And where it ends, at its last edge.</param>
/// <param name="Ascent">How far the line reaches up from the baseline, in user units.</param>
/// <param name="Descent">How far it reaches down, in user units (positive).</param>
/// <param name="Bounds">The line's box.</param>
public sealed record PdfPreviewLine(int Start, int Length, PdfPoint BaselineStart, PdfPoint BaselineEnd, double Ascent, double Descent, PdfRect Bounds);

/// <summary>
/// Where the caret goes before character <paramref name="Index"/> (after the last one, for the text's
/// length): on line <paramref name="Line"/>, at <paramref name="Baseline"/>, drawn from <paramref name="Bottom"/>
/// to <paramref name="Top"/>. A position where a line wraps is at the start of the next line; one
/// before the space it wraps after or before a line break, at the end of its line.
/// </summary>
public sealed record PdfCaretStop(int Index, int Line, PdfPoint Baseline, PdfPoint Top, PdfPoint Bottom);

/// <summary>Options for <see cref="PdfContentEditor.Apply"/>: where fonts for new characters come from, and vertical-text rules.</summary>
public sealed class PdfContentEditOptions
{
    /// <summary>Where fonts for new characters come from (the installed fonts by default).</summary>
    public SystemFontCatalog? Fonts { get; init; }

    /// <summary>Which digit runs typed into a vertical column are set as tate-chu-yoko (two digits by default).</summary>
    public PdfTateChuYoko TateChuYoko { get; init; } = PdfTateChuYoko.TwoDigits;
}

/// <summary>The result of a content edit: the new file and what the edit did.</summary>
public sealed class PdfContentEditResult
{
    /// <summary>The complete new PDF file.</summary>
    public required byte[] Bytes { get; init; }
    /// <summary>Fonts embedded for characters the document's own fonts do not have.</summary>
    public IReadOnlyList<string> EmbeddedFonts { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}
