using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfEngine.Vector.PdfA;

/// <summary>
/// Conformance level: basic (visual appearance), Unicode (text extractable), accessible (tagged).
/// PDF/A-4 has no levels: it uses <see cref="B"/> for plain PDF/A-4 and <see cref="F"/> for PDF/A-4f
/// (which may embed files of any kind).
/// </summary>
public enum PdfAConformance { B, U, A, F }

/// <summary>A PDF/A part and level: PDF/A-1b, PDF/A-2b, PDF/A-2u, PDF/A-3b, PDF/A-4, PDF/A-4f and so on.</summary>
public sealed record PdfAFlavor(int Part, PdfAConformance Level)
{
    public static readonly PdfAFlavor A1a = new(1, PdfAConformance.A);
    public static readonly PdfAFlavor A1b = new(1, PdfAConformance.B);
    public static readonly PdfAFlavor A2a = new(2, PdfAConformance.A);
    public static readonly PdfAFlavor A2b = new(2, PdfAConformance.B);
    public static readonly PdfAFlavor A2u = new(2, PdfAConformance.U);
    public static readonly PdfAFlavor A3a = new(3, PdfAConformance.A);
    public static readonly PdfAFlavor A3b = new(3, PdfAConformance.B);
    public static readonly PdfAFlavor A3u = new(3, PdfAConformance.U);
    /// <summary>PDF/A-4 (ISO 19005-4:2020), based on PDF 2.0.</summary>
    public static readonly PdfAFlavor A4 = new(4, PdfAConformance.B);
    /// <summary>PDF/A-4f: PDF/A-4 whose embedded files may be of any kind.</summary>
    public static readonly PdfAFlavor A4f = new(4, PdfAConformance.F);

    public override string ToString() => Part == 4 && Level != PdfAConformance.F
        ? "PDF/A-4"
        : $"PDF/A-{Part}{char.ToLowerInvariant(Level.ToString()[0])}";

    public static PdfAFlavor? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().ToUpperInvariant().Replace("PDF/A-", string.Empty).Replace("PDFA", string.Empty).Replace("-", string.Empty);
        if (t.Length < 1 || !int.TryParse(t[..1], out int part) || part is < 1 or > 4) return null;
        if (part == 4) return t.Length == 1 ? A4 : t.Length == 2 && t[1] == 'F' ? A4f : null;
        if (t.Length < 2) return null;
        return t[1] switch
        {
            'B' => new PdfAFlavor(part, PdfAConformance.B),
            'U' when part >= 2 => new PdfAFlavor(part, PdfAConformance.U),
            'A' => new PdfAFlavor(part, PdfAConformance.A),
            _ => null,
        };
    }
}

/// <summary>A requirement the document does not meet: the ISO 19005 clause, the test within it (veraPDF's numbering), and where.</summary>
public sealed record PdfAIssue(string Clause, int Test, string Message, string? Location = null)
{
    public string RuleId => $"{Clause}-{Test}";
    public override string ToString() => Location == null ? $"{RuleId}: {Message}" : $"{RuleId}: {Message} ({Location})";
}

public sealed class PdfAReport
{
    public required PdfAFlavor Flavor { get; init; }
    /// <summary>The conformance the document's metadata claims, or null.</summary>
    public PdfAFlavor? Claimed { get; init; }
    public IReadOnlyList<PdfAIssue> Issues { get; init; } = Array.Empty<PdfAIssue>();
    public bool IsCompliant => Issues.Count == 0;

    /// <summary>Issues grouped by rule, each with how often it occurs.</summary>
    public IEnumerable<(PdfAIssue First, int Count)> Summary =>
        Issues.GroupBy(i => i.RuleId).Select(g => (g.First(), g.Count())).OrderBy(g => g.Item1.Clause, StringComparer.Ordinal).ThenBy(g => g.Item1.Test);
}
