using PdfEngine.Geometry;
using PdfEngine.Rendering;
using PdfEngine.Vector.Direct2D;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Forms;
using PdfEngine.Vector.Oracle;
using PdfEngine.Vector.Services;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>Creating form fields: read back by this engine and by PDFium, drawn from their own appearance streams, and fillable.</summary>
public class FormDesignerTests
{
    private static PdfNewField[] AllKinds() =>
    [
        new() { Name = "name", Kind = PdfFormFieldKind.Text, Rect = new PdfRect(20, 340, 200, 24), Value = "Hello", FontSize = 12, Tooltip = "Full name", Required = true },
        new() { Name = "agree", Kind = PdfFormFieldKind.CheckBox, Rect = new PdfRect(20, 300, 20, 20), Checked = true },
        new()
        {
            Name = "ship", Kind = PdfFormFieldKind.RadioGroup, Value = "Express",
            RadioButtons = [new(1, new PdfRect(60, 300, 20, 20), "Standard"), new(1, new PdfRect(100, 300, 20, 20), "Express")],
        },
        new() { Name = "colour", Kind = PdfFormFieldKind.ComboBox, Rect = new PdfRect(20, 260, 120, 22), Options = ["Red", "Green", "Blue"], Value = "Green" },
        new()
        {
            Name = "sizes", Kind = PdfFormFieldKind.ListBox, Rect = new PdfRect(160, 220, 100, 60), Options = ["S", "M", "L"],
            MultiSelect = true, Selections = ["M", "L"],
        },
        new() { Name = "sign", Kind = PdfFormFieldKind.Signature, PageNumber = 3, Rect = new PdfRect(20, 400, 150, 40) },
    ];

    [Fact]
    public async Task AddFields_AllKinds_ReadBack()
    {
        await using var doc = await PdfEditableDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        doc.Apply(u => PdfFormDesigner.AddFields(u, AllKinds()));

        using var reopened = await PdfVectorDocument.OpenAsync(doc.Bytes);
        var form = PdfAcroForm.Read(reopened) ?? throw new Xunit.Sdk.XunitException("No form.");
        Assert.Equal(new[] { "name", "agree", "ship", "colour", "sizes", "sign" }, form.Fields.Select(f => f.FullName));

        var name = form["name"]!;
        Assert.Equal(PdfFormFieldKind.Text, name.Kind);
        Assert.Equal("Hello", name.Value);
        Assert.True(name.IsRequired);
        Assert.Equal("Full name", name.Tooltip);
        Assert.True(form["agree"]!.IsChecked);
        var ship = form["ship"]!;
        Assert.Equal(PdfFormFieldKind.RadioGroup, ship.Kind);
        Assert.Equal("Express", ship.Value);
        Assert.Equal(new[] { "Standard", "Express" }, ship.Widgets.Select(w => w.OnState));
        Assert.Equal(new[] { "Off", "Express" }, ship.Widgets.Select(w => w.AppearanceState));
        Assert.Equal(PdfFormFieldKind.ComboBox, form["colour"]!.Kind);
        Assert.Equal("Green", form["colour"]!.Value);
        Assert.Equal(new[] { "M", "L" }, form["sizes"]!.Values);
        Assert.True(form["sizes"]!.IsMultiSelect);
        Assert.Equal(PdfFormFieldKind.Signature, form["sign"]!.Kind);
        Assert.Equal(3, form["sign"]!.Widgets[0].PageNumber);

        using var oracle = new PdfiumOracle(doc.Bytes);
        Assert.Equal(6, oracle.Annots(0).Count(a => a.Subtype == "Widget"));
        Assert.Single(oracle.Annots(2), a => a.Subtype == "Widget");

        // The widgets are drawn from their own appearance streams: the text, the check, the chosen radio button.
        // (PDFium draws widgets only through its form-fill interface, which the oracle does not open.)
        using (var renderer = new Direct2DVectorRenderer())
        using (var page = await renderer.RenderDisplayListAsync(await reopened.GetPageDisplayListAsync(1), new RenderRequest { PageNumber = 1, Dpi = 72 }))
        {
            Assert.True(Dark(page, 22, 342, 60, 20) > 20, "text field");
            Assert.True(Dark(page, 23, 303, 14, 14) > 10, "check box");
            Assert.True(Dark(page, 104, 304, 12, 12) > Dark(page, 64, 304, 12, 12) + 10, "radio button");
        }
    }

    [Fact]
    public async Task AddFields_ThenFill_AndAddToAnExistingForm()
    {
        await using var doc = await PdfEditableDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        doc.Apply(u => PdfFormDesigner.AddFields(u, AllKinds().Take(2)));
        doc.Apply(u => PdfFormDesigner.AddFields(u, AllKinds().Skip(2)));

        using (var vector = await PdfVectorDocument.OpenAsync(doc.Bytes))
        {
            doc.Replace(PdfFormFiller.Apply(vector, doc.Bytes,
            [
                new PdfFieldChange("name", Text: "World"),
                new PdfFieldChange("agree", Checked: false),
                new PdfFieldChange("ship", Choice: "Standard"),
            ]));
        }

        using var filled = await PdfVectorDocument.OpenAsync(doc.Bytes);
        var form = PdfAcroForm.Read(filled)!;
        Assert.Equal(6, form.Fields.Count);
        Assert.Equal("World", form["name"]!.Value);
        Assert.False(form["agree"]!.IsChecked);
        Assert.Equal("Standard", form["ship"]!.Value);

        var full = PdfFullWriter.Rewrite(filled);
        using var rewritten = await PdfVectorDocument.OpenAsync(full);
        Assert.Equal(6, PdfAcroForm.Read(rewritten)!.Fields.Count);
    }

    [Fact]
    public async Task AddFields_RefusesBadInput_WithoutChangingTheDocument()
    {
        await using var doc = await PdfEditableDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        doc.Apply(u => PdfFormDesigner.AddFields(u, AllKinds().Take(1)));
        byte[] before = doc.Bytes;

        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfFormDesigner.AddFields(u, AllKinds().Take(1)))); // name used
        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfFormDesigner.AddFields(u,
            [new PdfNewField { Name = "a.b", Kind = PdfFormFieldKind.Text, Rect = new PdfRect(0, 0, 10, 10) }])));
        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfFormDesigner.AddFields(u,
            [new PdfNewField { Name = "c", Kind = PdfFormFieldKind.ComboBox, Rect = new PdfRect(0, 0, 10, 10) }])));
        Assert.Throws<ArgumentException>(() => doc.Apply(u => PdfFormDesigner.AddFields(u,
            [new PdfNewField { Name = "r", Kind = PdfFormFieldKind.RadioGroup, RadioButtons = [new(1, new PdfRect(0, 0, 10, 10), "A")] }])));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Apply(u => PdfFormDesigner.AddFields(u,
            [new PdfNewField { Name = "p", Kind = PdfFormFieldKind.Text, PageNumber = 4, Rect = new PdfRect(0, 0, 10, 10) }])));
        Assert.Throws<NotSupportedException>(() => doc.Apply(u => PdfFormDesigner.AddFields(u,
            [new PdfNewField { Name = "b", Kind = PdfFormFieldKind.PushButton, Rect = new PdfRect(0, 0, 10, 10) }])));
        Assert.Same(before, doc.Bytes);
    }

    /// <summary>Opaque pixels darker than mid-grey in a rectangle given in points (72 dpi render, origin at the bottom left, page 400 high).</summary>
    private static int Dark(RenderedPage page, double x, double y, double w, double h)
    {
        var span = page.Pixels.Span;
        int count = 0;
        for (int py = (int)(400 - y - h); py < (int)(400 - y); py++)
            for (int px = (int)x; px < (int)(x + w); px++)
            {
                int i = py * page.Stride + px * 4;
                if (span[i + 3] > 128 && span[i] + span[i + 1] + span[i + 2] < 384) count++;
            }
        return count;
    }
}
