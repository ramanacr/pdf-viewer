using PdfEngine.Vector.Document;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Parsing;

namespace PdfEngine.Vector.Services;

/// <summary>
/// A set of changed and new objects for one document, written as an incremental update (the
/// original bytes untouched, so signatures on them stay valid and an encrypted document's new
/// objects are encrypted with its key). A document whose cross-reference data had to be rebuilt
/// cannot take an update; it is then written whole by <see cref="PdfFullWriter"/>.
/// </summary>
public sealed class PdfUpdate
{
    private readonly byte[] _original;
    private readonly Dictionary<int, PdfObject> _objects = new();
    private int _next;

    public PdfUpdate(PdfVectorDocument document, byte[] original)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        _original = original ?? throw new ArgumentNullException(nameof(original));
        _next = PdfIncrementalWriter.NextObjectNumber(document);
    }

    public PdfVectorDocument Document { get; }
    public PdfObjectResolver Resolver => Document.Resolver;
    public bool HasChanges => _objects.Count > 0;
    public IReadOnlyDictionary<int, PdfObject> Objects => _objects;

    /// <summary>The object as it stands in this update: changed here, else as read.</summary>
    public PdfObject? Get(int number) => _objects.TryGetValue(number, out var o) ? o : Resolver.Resolve(number);

    /// <summary>Resolves a reference against this update, so a second edit of an object sees the first.</summary>
    public PdfObject? Resolve(PdfObject? obj) => obj is PdfIndirectRef r ? Get(r.ObjectNumber) : obj;

    public void Set(int number, PdfObject obj) => _objects[number] = obj;

    /// <summary>A new document information dictionary for the trailer's /Info, when the document had none.</summary>
    internal int? NewInfoNumber { get; set; }

    public int Add(PdfObject obj)
    {
        int number = _next++;
        _objects[number] = obj;
        return number;
    }

    public PdfIndirectRef AddRef(PdfObject obj) => new(Add(obj));

    /// <summary>The catalog's object number.</summary>
    public int RootNumber => Document.XrefTable.Trailer?["Root"] is PdfIndirectRef r
        ? r.ObjectNumber
        : throw new NotSupportedException("The document's catalog is not an indirect object.");

    public PdfDictionary Catalog => Get(RootNumber) as PdfDictionary ?? throw new InvalidOperationException("The catalog cannot be read.");

    /// <summary>The page's dictionary as it stands in this update, and its object number.</summary>
    public (int Number, PdfDictionary Page) Page(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > Document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber), $"Page {pageNumber} is outside the document's {Document.PageCount} pages.");
        int number = Document.PageTree.PageObjectNumbers[pageNumber - 1];
        if (number <= 0)
            throw new NotSupportedException($"Page {pageNumber} is a direct object and cannot be changed in an update.");
        return (number, Get(number) as PdfDictionary ?? throw new InvalidOperationException($"Page {pageNumber} cannot be read."));
    }

    /// <summary>
    /// True when <paramref name="bytes"/> (the bytes of <paramref name="document"/>) can take an
    /// incremental update: the cross-reference data was read, not rebuilt, and the file has a
    /// startxref. Otherwise a change rewrites the whole file, which breaks every signature in it.
    /// </summary>
    public static bool TakesIncrementalUpdate(PdfVectorDocument document, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bytes);
        return !document.WasRepaired && PdfIncrementalWriter.FindStartXref(bytes) >= 0;
    }

    /// <summary>The bytes with this update applied; the original bytes when nothing changed.</summary>
    public byte[] Commit(bool forceFullRewrite = false)
    {
        if (_objects.Count == 0 && !forceFullRewrite) return _original;
        if (!forceFullRewrite && TakesIncrementalUpdate(Document, _original))
            return PdfIncrementalWriter.Append(_original, Document, _objects, NewInfoNumber);
        return PdfFullWriter.Rewrite(Document, _objects, NewInfoNumber);
    }

    // ------------------------------------------------------------------ small builders

    internal static PdfDictionary With(PdfDictionary d, params (string Key, PdfObject? Value)[] changes)
    {
        var entries = new Dictionary<string, PdfObject>(d.Entries);
        foreach (var (k, v) in changes)
        {
            if (v == null) entries.Remove(k);
            else entries[k] = v;
        }
        return new PdfDictionary(entries);
    }

    internal static PdfArray Array(IEnumerable<PdfObject> items) => new(items.ToList());

    internal static PdfArray Numbers(params double[] values) =>
        new(values.Select(v => (PdfObject)(Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e15 ? new PdfInteger((long)Math.Round(v)) : new PdfReal(Math.Round(v, 4)))).ToList());
}
