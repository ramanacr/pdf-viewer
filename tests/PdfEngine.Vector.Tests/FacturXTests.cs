using System.Text;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Invoices;
using PdfEngine.Vector.Oracle;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>Factur-X / ZUGFeRD hybrid invoices: embedding the XML as PDF/A-3b with its metadata, and reading it back.</summary>
public class FacturXTests
{
    private static byte[] Invoice(string guideline) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="UTF-8"?>
        <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
            xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
            xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100">
          <rsm:ExchangedDocumentContext>
            <ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>{guideline}</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter>
          </rsm:ExchangedDocumentContext>
          <rsm:ExchangedDocument>
            <ram:ID>INV-0001</ram:ID>
            <ram:TypeCode>380</ram:TypeCode>
            <ram:IssueDateTime><udt:DateTimeString format="102">20261201</udt:DateTimeString></ram:IssueDateTime>
          </rsm:ExchangedDocument>
          <rsm:SupplyChainTradeTransaction/>
        </rsm:CrossIndustryInvoice>
        """);

    /// <summary>A page with vector content only, so the conversion needs no fonts.</summary>
    private static byte[] Page()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("0 0 1 rg 20 20 100 50 re f");
        return b.Build();
    }

    [Theory]
    [InlineData("urn:factur-x.eu:1p0:minimum", PdfFacturXProfile.Minimum)]
    [InlineData("urn:factur-x.eu:1p0:basicwl", PdfFacturXProfile.BasicWL)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", PdfFacturXProfile.Basic)]
    [InlineData("urn:cen.eu:en16931:2017", PdfFacturXProfile.EN16931)]
    [InlineData("urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", PdfFacturXProfile.Extended)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0", PdfFacturXProfile.XRechnung)]
    public void DetectProfile_FromTheGuidelineId(string guideline, PdfFacturXProfile profile) =>
        Assert.Equal(profile, PdfFacturX.DetectProfile(Invoice(guideline)));

    [Fact]
    public void DetectProfile_RefusesOtherXml()
    {
        Assert.Throws<FormatException>(() => PdfFacturX.DetectProfile("<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"/>"u8.ToArray()));
        Assert.Throws<FormatException>(() => PdfFacturX.DetectProfile("<!DOCTYPE x [<!ENTITY e \"a\">]><x>&e;</x>"u8.ToArray()));
        Assert.Null(PdfFacturX.DetectProfile(Invoice("urn:example:unknown")));
    }

    [Fact]
    public async Task Create_WritesPdfA3b_WithTheInvoiceAndMetadata()
    {
        byte[] pdf = Page();
        byte[] xml = Invoice("urn:cen.eu:en16931:2017");
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        var result = PdfFacturX.Create(doc, pdf, xml);
        Assert.Equal(PdfFacturXProfile.EN16931, result.Profile);
        Assert.Equal("factur-x.xml", result.FileName);
        Assert.True(result.Report.IsCompliant, string.Join("\n", result.Report.Issues.Select(i => i.ToString())));

        using var after = await PdfVectorDocument.OpenAsync(result.Bytes);
        Assert.Equal(PdfAFlavor.A3b, PdfAValidator.ClaimedFlavor(after));
        var invoice = PdfFacturX.Read(after)!;
        Assert.Equal("factur-x.xml", invoice.FileName);
        Assert.Equal(xml, invoice.Xml);
        Assert.Equal(PdfFacturXProfile.EN16931, invoice.Profile);
        Assert.Equal("EN 16931", invoice.ConformanceLevel);
        Assert.Equal("1.0", invoice.Version);
        Assert.Equal("Alternative", invoice.Relationship);
        Assert.Equal("text/xml", Assert.Single(PdfAttachments.List(after)).MimeType);

        using var oracle = new PdfiumOracle(result.Bytes);
        Assert.Equal(1, oracle.PageCount);
    }

    [Fact]
    public async Task Create_ReplacesAnEarlierInvoice_AndKeepsOtherAttachments()
    {
        byte[] pdf = Page();
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
            pdf = PdfAttachments.Add(doc, pdf, "notes.txt", "hello"u8.ToArray(), mimeType: "text/plain");
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
            pdf = PdfFacturX.Create(doc, pdf, Invoice("urn:factur-x.eu:1p0:minimum")).Bytes;
        using (var doc = await PdfVectorDocument.OpenAsync(pdf))
        {
            Assert.Equal("Data", PdfFacturX.Read(doc)!.Relationship);
            var again = PdfFacturX.Create(doc, pdf, Invoice("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0"));
            Assert.True(again.Report.IsCompliant, string.Join("\n", again.Report.Issues.Select(i => i.ToString())));
            pdf = again.Bytes;
        }
        using var final = await PdfVectorDocument.OpenAsync(pdf);
        Assert.Equal(new[] { "notes.txt", "xrechnung.xml" }, PdfAttachments.List(final).Select(a => a.Name).Order());
        var invoice = PdfFacturX.Read(final)!;
        Assert.Equal("xrechnung.xml", invoice.FileName);
        Assert.Equal("XRECHNUNG", invoice.ConformanceLevel);
    }

    [Fact]
    public async Task Create_NeedsAProfile_AndRead_FindsNoneInAPlainDocument()
    {
        byte[] pdf = Page();
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        Assert.Throws<ArgumentException>(() => PdfFacturX.Create(doc, pdf, Invoice("urn:example:unknown")));
        var given = PdfFacturX.Create(doc, pdf, Invoice("urn:example:unknown"), new PdfFacturXOptions { Profile = PdfFacturXProfile.Extended });
        Assert.Equal(PdfFacturXProfile.Extended, given.Profile);
        Assert.Null(PdfFacturX.Read(doc));
    }
}
