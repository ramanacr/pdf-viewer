using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PdfEngine.Vector.Editing;
using PdfViewer.ViewModels;

namespace PdfViewer.Views;

/// <summary>
/// The formatting bar over a paragraph being edited: font, size, bold, italic, colour and alignment,
/// for the selection or the text typed next. It shows the look at the caret or of the selection, blank
/// (or neither on nor off) where the selection mixes looks. Its buttons never take the keyboard focus
/// from the paragraph; after a font or size is chosen the focus goes back to it.
/// </summary>
public sealed class TextFormatBar : Border
{
    private static readonly double[] Sizes = { 8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 72 };
    private static readonly (string Name, Color Color)[] Palette =
    {
        ("Black", Colors.Black), ("Dark gray", Color.FromRgb(0x59, 0x59, 0x59)), ("Gray", Color.FromRgb(0xA6, 0xA6, 0xA6)), ("White", Colors.White),
        ("Red", Color.FromRgb(0xC0, 0x00, 0x00)), ("Orange", Color.FromRgb(0xED, 0x7D, 0x31)), ("Yellow", Color.FromRgb(0xFF, 0xC0, 0x00)), ("Green", Color.FromRgb(0x00, 0xB0, 0x50)),
        ("Blue", Color.FromRgb(0x00, 0x70, 0xC0)), ("Dark blue", Color.FromRgb(0x00, 0x20, 0x60)), ("Purple", Color.FromRgb(0x70, 0x30, 0xA0)), ("Brown", Color.FromRgb(0x84, 0x3C, 0x0C)),
    };
    private static IReadOnlyList<string>? s_families;

    private readonly ParagraphEditSession _session;
    private readonly UIElement _returnFocusTo;
    private readonly ComboBox _family;
    private readonly ComboBox _size;
    private readonly ToggleButton _bold;
    private readonly ToggleButton _italic;
    private readonly Rectangle _colorBar;
    private readonly Popup _palette;
    private readonly List<(ToggleButton Button, PdfTextAlignment Alignment)> _alignments = new();

    /// <param name="returnFocusTo">Where the keyboard focus goes after a font or size is chosen (the paragraph).</param>
    public TextFormatBar(ParagraphEditSession session, UIElement returnFocusTo)
    {
        _session = session;
        _returnFocusTo = returnFocusTo;
        SetResourceReference(BackgroundProperty, "ToolbarBgBrush");
        SetResourceReference(BorderBrushProperty, "BorderBrush");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(4, 2, 4, 2);
        AutomationProperties.SetName(this, "Text formatting");
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        Child = panel;

        _family = Combo("Font", 150, Families());
        _size = Combo("Font size", 60, Sizes.Select(s => s.ToString(CultureInfo.CurrentCulture)).ToList());
        panel.Children.Add(_family);
        panel.Children.Add(_size);

        _bold = Toggle(new TextBlock { Text = "B", FontWeight = FontWeights.Bold, FontSize = 14 }, "Bold (Ctrl+B)", () => _session.ToggleBoldCommand.Execute(null));
        _italic = Toggle(new TextBlock { Text = "I", FontStyle = FontStyles.Italic, FontFamily = new FontFamily("Georgia, Times New Roman"), FontSize = 14 },
            "Italic (Ctrl+I)", () => _session.ToggleItalicCommand.Execute(null));
        panel.Children.Add(Separator());
        panel.Children.Add(_bold);
        panel.Children.Add(_italic);

        _colorBar = new Rectangle { Height = 3, Width = 14, Margin = new Thickness(0, 1, 0, 0) };
        var color = new Button
        {
            Content = new StackPanel { Children = { new TextBlock { Text = "A", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center }, _colorBar } },
            ToolTip = "Text colour",
            Focusable = false,
        };
        color.SetResourceReference(StyleProperty, "ToolbarIconButton");
        _palette = PalettePopup(color);
        color.Click += (_, _) => _palette.IsOpen = true;
        panel.Children.Add(color);

        panel.Children.Add(Separator());
        var paragraph = new Button
        {
            Content = new TextBlock { Text = "\u00B6", FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center },
            ToolTip = "New paragraph below (Enter at the end of a paragraph)",
            Focusable = false,
        };
        paragraph.SetResourceReference(StyleProperty, "ToolbarIconButton");
        paragraph.Click += (_, _) => _session.NewParagraphBelowCommand.Execute(null);
        panel.Children.Add(paragraph);

        panel.Children.Add(Separator());
        foreach (var (alignment, name) in new[] { (PdfTextAlignment.Left, "Align left"), (PdfTextAlignment.Center, "Centre"), (PdfTextAlignment.Right, "Align right"), (PdfTextAlignment.Justified, "Justify") })
        {
            var button = Toggle(AlignmentIcon(alignment), name, () => _session.AlignCommand.Execute(alignment));
            _alignments.Add((button, alignment));
            panel.Children.Add(button);
        }

        _session.PropertyChanged += OnSessionChanged;
        Refresh();
    }

    /// <summary>Stops following the session (the bar is being removed).</summary>
    public void Detach() => _session.PropertyChanged -= OnSessionChanged;

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess()) Dispatcher.BeginInvoke(Refresh);
        else Refresh();
    }

    /// <summary>The look at the caret, or of the selection.</summary>
    private void Refresh()
    {
        if (!_family.IsKeyboardFocusWithin) _family.Text = _session.FontFamilyAtCaret ?? string.Empty;
        if (!_size.IsKeyboardFocusWithin) _size.Text = _session.FontSizeAtCaret?.ToString("0.#", CultureInfo.CurrentCulture) ?? string.Empty;
        _bold.IsChecked = _session.IsBold;
        _italic.IsChecked = _session.IsItalic;
        _colorBar.Fill = _session.ColorAtCaret is { } c ? new SolidColorBrush(c) : Brushes.Transparent;
        foreach (var (button, alignment) in _alignments) button.IsChecked = _session.Alignment == alignment;
    }

    private static IReadOnlyList<string> Families() =>
        s_families ??= Fonts.SystemFontFamilies.Select(f => f.Source).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();

    private ComboBox Combo(string name, double width, IReadOnlyList<string> items)
    {
        var combo = new ComboBox { IsEditable = true, Width = width, Height = 26, Margin = new Thickness(2, 0, 2, 0), ItemsSource = items, ToolTip = name, VerticalContentAlignment = VerticalAlignment.Center };
        // The installed families are many: only the shown ones are made.
        combo.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        AutomationProperties.SetName(combo, name);
        combo.DropDownClosed += (_, _) => Choose(combo);
        combo.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Choose(combo);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Refresh();
                _returnFocusTo.Focus();
            }
        };
        return combo;
    }

    /// <summary>The font or size typed or picked, for the selection or the text typed next; then back to the paragraph.</summary>
    private void Choose(ComboBox combo)
    {
        string text = combo.Text.Trim();
        if (ReferenceEquals(combo, _family))
        {
            if (text.Length > 0 && !string.Equals(text, _session.FontFamilyAtCaret, StringComparison.OrdinalIgnoreCase)) _session.SetFontFamily(text);
        }
        else if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double size) && size != _session.FontSizeAtCaret)
            _session.SetFontSize(size);
        Refresh();
        _returnFocusTo.Focus();
    }

    private ToggleButton Toggle(object content, string tip, Action action)
    {
        var button = new ToggleButton { Content = content, ToolTip = tip, Focusable = false };
        button.SetResourceReference(StyleProperty, "ToolbarToggleButton");
        button.Click += (_, _) =>
        {
            action();
            Refresh(); // the session's state, not the button's own toggling
        };
        return button;
    }

    private static Border Separator()
    {
        var line = new Border { Width = 1, Margin = new Thickness(4, 6, 4, 6) };
        line.SetResourceReference(BackgroundProperty, "BorderBrush");
        return line;
    }

    private Popup PalettePopup(UIElement target)
    {
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(4) };
        foreach (var (name, color) in Palette)
        {
            var swatch = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(2), Focusable = false, ToolTip = name,
                Background = new SolidColorBrush(color), BorderThickness = new Thickness(1),
            };
            swatch.SetResourceReference(BorderBrushProperty, "BorderBrush");
            AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) =>
            {
                _palette.IsOpen = false;
                _session.SetColor(color);
                Refresh();
            };
            grid.Children.Add(swatch);
        }
        var border = new Border { Child = grid, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) };
        border.SetResourceReference(BackgroundProperty, "ToolbarBgBrush");
        border.SetResourceReference(BorderBrushProperty, "BorderBrush");
        return new Popup { Child = border, PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
    }

    /// <summary>Four lines set as the alignment sets them.</summary>
    private static Path AlignmentIcon(PdfTextAlignment alignment)
    {
        double[] widths = alignment == PdfTextAlignment.Justified ? new[] { 14.0, 14, 14, 14 } : new[] { 14.0, 9, 14, 7 };
        var geometry = new GeometryGroup();
        for (int i = 0; i < widths.Length; i++)
        {
            double w = widths[i];
            double x = alignment switch { PdfTextAlignment.Center => (14 - w) / 2, PdfTextAlignment.Right => 14 - w, _ => 0 };
            geometry.Children.Add(new RectangleGeometry(new Rect(x, 1 + i * 3.5, w, 1.5)));
        }
        geometry.Freeze();
        var path = new Path { Data = geometry, Width = 14, Height = 14 };
        path.SetResourceReference(Shape.FillProperty, "IconBrush");
        return path;
    }
}
