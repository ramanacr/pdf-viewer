using PdfEngine.Vector.Document;
using PdfEngine.Vector.Forms;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>XFA forms: reading the packets, template and data, and converting a static form to AcroForm.</summary>
public class XfaTests
{
    private const string Template = """
        <template xmlns="http://www.xfa.org/schema/xfa-template/3.3/">
          <subform name="form1" layout="tb">
            <subform>
              <field name="Name" w="100mm" h="9mm"><ui><textEdit/></ui></field>
              <field name="Agree"><ui><checkButton/></ui></field>
              <field name="Note"/>
            </subform>
            <subform name="Address"><field name="City"><ui><textEdit/></ui></field></subform>
          </subform>
        </template>
        """;

    private const string Datasets = """
        <xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/">
          <xfa:data>
            <form1>
              <Name>Ada Lovelace</Name>
              <Agree>1</Agree>
              <Note/>
              <Address><City>London</City></Address>
              <Extra>no field</Extra>
            </form1>
          </xfa:data>
        </xfa:datasets>
        """;

    /// <summary>A static XFA form: AcroForm fields named as the XFA processor names them, and the XFA packets as an array.</summary>
    private static byte[] StaticForm(bool dynamic = false, bool asOneStream = false)
    {
        var b = new VectorPdfBuilder();
        int helv = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        b.AddPage("", $"<< /Font << /Helv {helv} 0 R >> >>", mediaBox: "[0 0 400 400]");
        int name = b.Add("<< /FT /Tx /T (form1[0].#subform[0].Name[0]) /Rect [20 360 380 380] /DA (/Helv 10 Tf 0 g) >>");
        int on = b.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", "0 0 1 rg 0 0 20 20 re f");
        int off = b.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", "");
        int agree = b.Add($"<< /FT /Btn /T (form1[0].#subform[0].Agree[0]) /Rect [20 330 40 350] /V /Off /AS /Off /AP << /N << /1 {on} 0 R /Off {off} 0 R >> >> >>");
        int city = b.Add("<< /FT /Tx /T (form1[0].Address[0].City[0]) /Rect [20 300 380 320] /DA (/Helv 10 Tf 0 g) >>");
        string preamble = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">";
        string xfa;
        if (asOneStream)
            xfa = $"{b.AddStream(string.Empty, preamble + Template + Datasets + "</xdp:xdp>")} 0 R";
        else
        {
            int pre = b.AddStream(string.Empty, preamble);
            int template = b.AddStream(string.Empty, Template, flate: true);
            int datasets = b.AddStream(string.Empty, Datasets);
            int post = b.AddStream(string.Empty, "</xdp:xdp>");
            xfa = $"[(preamble) {pre} 0 R (template) {template} 0 R (datasets) {datasets} 0 R (postamble) {post} 0 R]";
        }
        string fields = dynamic ? "" : $"{name} 0 R {agree} 0 R {city} 0 R";
        int acro = b.Add($"<< /Fields [{fields}] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv {helv} 0 R >> >> /XFA {xfa} >>");
        b.WithCatalog($"/AcroForm {acro} 0 R" + (dynamic ? " /NeedsRendering true" : ""));
        return b.Build();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Read_PacketsTemplateAndData(bool asOneStream)
    {
        using var doc = await PdfVectorDocument.OpenAsync(StaticForm(asOneStream: asOneStream));
        var xfa = PdfXfa.Read(doc)!;
        Assert.False(xfa.IsDynamic);
        if (asOneStream) Assert.Equal("xdp", Assert.Single(xfa.Packets).Name);
        else
        {
            Assert.Equal(new[] { "preamble", "template", "datasets", "postamble" }, xfa.Packets.Select(p => p.Name));
            Assert.Contains("checkButton", xfa.Packet("template")); // the Flate-compressed packet is decoded
        }

        Assert.Equal(new[] { "form1.Name", "form1.Agree", "form1.Note", "form1.Address.City" }, xfa.Fields.Select(f => f.Path));
        Assert.Equal(new[] { "textEdit", "checkButton", "", "textEdit" }, xfa.Fields.Select(f => f.Ui));
        Assert.Contains(new PdfXfaValue("form1[0].Name[0]", "Ada Lovelace"), xfa.Values);
        Assert.Contains(new PdfXfaValue("form1[0].Note[0]", ""), xfa.Values);
        Assert.Contains(new PdfXfaValue("form1[0].Address[0].City[0]", "London"), xfa.Values);
        Assert.DoesNotContain(xfa.Values, v => v.Path == "form1[0]" || v.Path == "form1[0].Address[0]");

        using var plain = await PdfVectorDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        Assert.Null(PdfXfa.Read(plain));
    }

    [Fact]
    public async Task ConvertToAcroForm_FillsTheFields_AndRemovesXfa()
    {
        await using var doc = await PdfEditableDocument.OpenAsync(StaticForm());
        var result = PdfXfa.ConvertToAcroForm(doc);
        Assert.Equal(new[] { "form1[0].#subform[0].Name[0]", "form1[0].#subform[0].Agree[0]", "form1[0].Address[0].City[0]" }, result.Filled);
        Assert.Equal(new[] { "form1[0].Note[0]", "form1[0].Extra[0]" }, result.Unmatched);

        using var after = await PdfVectorDocument.OpenAsync(doc.Bytes);
        Assert.Null(PdfXfa.Read(after));
        var form = PdfAcroForm.Read(after)!;
        Assert.Equal("Ada Lovelace", form["form1[0].#subform[0].Name[0]"]!.Value);
        Assert.Equal("London", form["form1[0].Address[0].City[0]"]!.Value);
        Assert.True(form["form1[0].#subform[0].Agree[0]"]!.IsChecked);
        Assert.False(after.Catalog.ContainsKey("NeedsRendering"));
        Assert.NotNull(form["form1[0].#subform[0].Name[0]"]!.Widgets[0]);
    }

    [Fact]
    public async Task ConvertToAcroForm_RefusesDynamicForms()
    {
        await using var doc = await PdfEditableDocument.OpenAsync(StaticForm(dynamic: true));
        Assert.True(PdfXfa.Read(doc.Vector)!.IsDynamic);
        Assert.Throws<NotSupportedException>(() => PdfXfa.ConvertToAcroForm(doc));
        Assert.False(doc.IsModified);

        await using var plain = await PdfEditableDocument.OpenAsync(NativeDocumentServicesTests.ThreePages());
        Assert.Throws<InvalidOperationException>(() => PdfXfa.ConvertToAcroForm(plain));
    }

    [Fact]
    public async Task Read_RefusesDtdsAndBadXml()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("");
        int xfa = b.AddStream(string.Empty, "<!DOCTYPE x [<!ENTITY e \"boom\">]><xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">&e;</xdp:xdp>");
        int acro = b.Add($"<< /Fields [] /XFA {xfa} 0 R >>");
        b.WithCatalog($"/AcroForm {acro} 0 R");
        using var doc = await PdfVectorDocument.OpenAsync(b.Build());
        Assert.Throws<FormatException>(() => PdfXfa.Read(doc));
    }

    [Theory]
    [InlineData("form1[0].#subform[0].Name[0]", "form1[0].Name[0]")]
    [InlineData("form1.Address.City", "form1[0].Address[0].City[0]")]
    [InlineData("form1[0].#subform[1].#area[0].Row[2]", "form1[0].Row[2]")]
    public void Key_DropsUnnamedSubforms(string fullName, string key) => Assert.Equal(key, PdfXfa.Key(fullName));
}
