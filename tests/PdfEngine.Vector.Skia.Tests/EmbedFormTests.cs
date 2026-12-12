using PdfEngine.Vector.Tests.Fixtures;
using PdfViewer.Web.Engine;
using PdfViewer.Web.Engine.Annotations;
using Xunit;

namespace PdfEngine.Vector.Skia.Tests;

/// <summary>
/// The form APIs of the embed SDK (0.7) on the web viewer's edit session: the field list, values
/// set from the host page (strict and lenient), a form reset, and form data out and back in.
/// </summary>
public class EmbedFormTests
{
    private static async Task<(ViewerDocument Doc, ViewerEditSession Session)> OpenForm()
    {
        var doc = await ViewerDocument.OpenAsync(FormPdfFixture.Build());
        return (doc, await ViewerEditSession.StartAsync(doc));
    }

    [Fact]
    public async Task Fields_AreListed_WithTheirTypes_Values_Options_AndPages()
    {
        var (doc, _) = await OpenForm();
        await using var _d = doc;
        var fields = await doc.GetFormFieldsAsync();
        Assert.Equal(["person.name", "notes", "zip", "agree", "colour", "city", "fruit"], fields.Select(f => f.Name).Take(7));
        var zip = fields.Single(f => f.Name == "zip");
        Assert.Equal((ViewerFieldType.Text, 5), (zip.Type, zip.MaxLength));
        Assert.True(fields.Single(f => f.Name == "notes").Multiline);
        var colour = fields.Single(f => f.Name == "colour");
        Assert.Equal(ViewerFieldType.Radio, colour.Type);
        Assert.Equal(["Red", "Blue"], colour.States);
        Assert.Equal(["Off"], colour.Values);
        var city = fields.Single(f => f.Name == "city");
        Assert.Equal(["PAR"], city.Values);
        Assert.Equal([("PAR", "Paris"), ("ROM", "Rome")], city.Options);
        Assert.Equal([1], city.Pages);
    }

    [Fact]
    public async Task SetFieldValues_Strict_IsAllOrNone()
    {
        var (doc, session) = await OpenForm();
        await using var _d = doc;

        var unknown = Assert.Throws<ViewerAnnotationException>(() => session.SetFieldValues([("zip", ["12345"]), ("nope", ["x"])], strict: true));
        Assert.Contains("\"nope\"", unknown.Message);
        var refused = Assert.Throws<ViewerAnnotationException>(() => session.SetFieldValues([("zip", ["12345"]), ("city", ["BER"])], strict: true));
        Assert.StartsWith("city: ", refused.Message);
        Assert.False(session.IsDirty);

        // The second radio button's own state is accepted; a long zip is cut to /MaxLen.
        var update = session.SetFieldValues([("colour", ["Blue"]), ("zip", ["123456789"]), ("city", ["ROM"]), ("person.name", ["Ada"])], strict: true);
        Assert.Equal(["colour", "zip", "city", "person.name"], update.Changed);
        var result = await session.ApplyAsync();
        Assert.Null(result.Refused ?? result.Failed);
        var fields = await doc.GetFormFieldsAsync();
        Assert.Equal(["Blue"], fields.Single(f => f.Name == "colour").Values);
        Assert.Equal(["12345"], fields.Single(f => f.Name == "zip").Values);
        Assert.Equal(["ROM"], fields.Single(f => f.Name == "city").Values);

        // The same values again change nothing.
        Assert.Empty(session.SetFieldValues([("city", ["ROM"])], strict: true).Changed);
    }

    [Fact]
    public async Task SetFieldValues_Lenient_SkipsAndReports()
    {
        var (doc, session) = await OpenForm();
        await using var _d = doc;
        var update = session.SetFieldValues([("zip", ["111"]), ("nope", ["x"]), ("agree", ["Maybe"]), ("zip", ["222"])], strict: false);
        Assert.Equal(["zip"], update.Changed);
        Assert.Equal(["nope"], update.Unknown);
        Assert.Equal("agree", Assert.Single(update.Refused).Name);
        Assert.Equal(["222"], session.ValueOf("zip")); // the last value of a name given twice
    }

    [Fact]
    public async Task ResetFields_GoesBackToTheDefaults()
    {
        var (doc, session) = await OpenForm();
        await using var _d = doc;
        session.SetFieldValues([("zip", ["12345"]), ("agree", ["Yes"]), ("colour", ["Red"])], strict: true);
        await session.ApplyAsync();

        Assert.Throws<ViewerAnnotationException>(() => session.ResetFields(["nope"]));
        Assert.Equal(["zip"], session.ResetFields(["zip"]));
        Assert.Equal(["agree", "colour"], session.ResetFields().Where(n => n is "agree" or "colour"));
        var result = await session.ApplyAsync();
        Assert.Null(result.Refused ?? result.Failed);
        var fields = await doc.GetFormFieldsAsync();
        Assert.Equal([""], fields.Single(f => f.Name == "zip").Values);
        Assert.Equal(["Off"], fields.Single(f => f.Name == "agree").Values);
        Assert.Equal(["Off"], fields.Single(f => f.Name == "colour").Values);
    }

    [Fact]
    public async Task FormData_GoesOut_AsXfdfAndFdf_AndBackIn()
    {
        var (doc, session) = await OpenForm();
        await using var _d = doc;
        session.SetFieldValues([("person.name", ["Ada"]), ("city", ["ROM"])], strict: true);
        await session.ApplyAsync();
        string xfdf = await doc.ExportFormXfdfAsync("form.pdf");
        Assert.Contains("<field name=\"person\">", xfdf);
        Assert.Contains("Ada", xfdf);
        byte[] fdf = await doc.ExportFormFdfAsync("form.pdf");
        Assert.StartsWith("%FDF", System.Text.Encoding.ASCII.GetString(fdf, 0, 4));

        var (doc2, session2) = await OpenForm();
        await using var _d2 = doc2;
        var values = PdfEngine.Vector.Services.PdfFormService.ReadXfdf(System.Text.Encoding.UTF8.GetBytes(xfdf));
        var update = session2.SetFieldValues(values, strict: false);
        Assert.Contains("person.name", update.Changed);
        Assert.Contains("city", update.Changed);
        await session2.ApplyAsync();
        Assert.Equal(["Ada"], (await doc2.GetFormFieldsAsync()).Single(f => f.Name == "person.name").Values);

        var fromFdf = PdfEngine.Vector.Services.PdfFormService.ReadFdf(fdf);
        Assert.Contains(fromFdf, v => v.Name == "city" && v.Values.SequenceEqual(["ROM"]));
    }
}
