using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfEngine.Geometry;
using PdfEngine.Vector.Editing;

namespace PdfViewer.ViewModels;

public enum ContentEditKind { Text, Image }

/// <summary>A paragraph or image of a page, as the edit layer shows it.</summary>
public sealed partial class ContentEditItem : ObservableObject
{
    public required ContentEditKind Kind { get; init; }
    /// <summary>The id the engine knows it by (valid for the revision it was read from).</summary>
    public required int Id { get; init; }
    public required int PageNumber { get; init; }
    /// <summary>Normalized to the unrotated page, top-left origin (like every page overlay).</summary>
    public required Rect Bounds { get; init; }
    /// <summary>The page's crop box (user space), which <see cref="Bounds"/> is normalized to.</summary>
    public PdfRect CropBox { get; init; }

    // ---- paragraphs
    public string Text { get; init; } = string.Empty;
    public string FontName { get; init; } = string.Empty;
    /// <summary>An installed family that looks like the paragraph's font, for editing it on screen.</summary>
    public string? FontFamily { get; init; }
    /// <summary>Em height, in points.</summary>
    public double FontSize { get; init; }
    public double LineSpacing { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public Color Color { get; init; } = Colors.Black;
    public PdfTextAlignment Alignment { get; init; }
    /// <summary>Baseline direction in user space (counter-clockwise from +x); the layer turns the editor by its opposite.</summary>
    public double AngleDegrees { get; init; }

    /// <summary>Text written in vertical lines (columns), as in vertical Japanese.</summary>
    public bool Vertical { get; init; }
    public int LineCount { get; init; } = 1;
    /// <summary>The paragraph's text as runs of one look each (offsets in <see cref="Text"/>).</summary>
    public IReadOnlyList<PdfTextRun> Runs { get; init; } = Array.Empty<PdfTextRun>();

    // ---- images
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>A paragraph being edited reaches over it (it did not before): outlined in a warning colour.</summary>
    [ObservableProperty]
    private bool _isOverlapped;

    public string AccessibleName => Kind == ContentEditKind.Text
        ? $"Paragraph: {(Text.Length > 60 ? Text[..57] + "..." : Text)}"
        : $"Image, {PixelWidth} by {PixelHeight} pixels";
}
