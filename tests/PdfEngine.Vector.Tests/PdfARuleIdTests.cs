using System.Linq;
using System.Threading.Tasks;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.PdfA;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>
/// The validator's rule IDs are veraPDF's (clause and test number of its validation profiles), so a report
/// can be compared rule by rule with veraPDF's. A rule whose test number differs between PDF/A-1 and
/// PDF/A-2 is reported under the number of the part being checked.
/// </summary>
public class PdfARuleIdTests
{
    /// <summary>A page with a translucent graphics state and a translucent, coloured note whose appearance has a /D entry.</summary>
    private static byte[] Translucent()
    {
        var b = new VectorPdfBuilder();
        int gs = b.Add("<< /Type /ExtGState /CA 0.5 /ca 0.5 /BM /NoSuchMode >>");
        int ap = b.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", "");
        int note = b.Add($"<< /Type /Annot /Subtype /Square /Rect [300 300 320 320] /F 4 /CA 0.5 /C [1 0 0] /AP << /N {ap} 0 R /D {ap} 0 R >> >>");
        b.AddPage("/GS1 gs 0 0 1 RG 40 500 200 100 re S", $"<< /ExtGState << /GS1 {gs} 0 R >> >>", mediaBox: "[0 0 612 792]", extra: $"/Annots [{note} 0 R]");
        b.WithCatalog("/AA << /WC << /S /Named /N /NextPage >> >>");
        return b.Build();
    }

    private static async Task<System.Collections.Generic.HashSet<string>> Rules(byte[] pdf, PdfAFlavor flavour)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        return PdfAValidator.Validate(doc, pdf, flavour).Issues.Select(i => i.RuleId).ToHashSet();
    }

    [Fact]
    public async Task PdfA1_UsesThePart1TestNumbers()
    {
        var rules = await Rules(Translucent(), PdfAFlavor.A1b);
        Assert.Contains("6.4-5", rules);   // /CA in a graphics state
        Assert.Contains("6.4-6", rules);   // /ca in a graphics state
        Assert.Contains("6.4-4", rules);   // a blend mode other than Normal
        Assert.Contains("6.5.3-1", rules); // a translucent annotation
        Assert.Contains("6.5.3-3", rules); // /C without an RGB output intent
        Assert.Contains("6.5.3-4", rules); // an appearance with more than /N
        Assert.Contains("6.6.2-3", rules); // additional actions in the catalog
        Assert.DoesNotContain("6.4-2", rules);
    }

    [Fact]
    public async Task PdfA2_UsesThePart2TestNumbers()
    {
        var rules = await Rules(Translucent(), PdfAFlavor.A2b);
        Assert.Contains("6.2.10-1", rules); // a blend mode ISO 32000-1 does not define
        Assert.Contains("6.3.3-2", rules);  // an appearance with more than /N
        Assert.Contains("6.5.2-1", rules);  // additional actions in the catalog
        Assert.DoesNotContain("6.3.3-4", rules); // the normal appearance is a stream; PDF/A-2 has no /C rule
        Assert.Contains("6.2.10-2", rules);  // transparency without an output intent or a group colour space
    }
}
