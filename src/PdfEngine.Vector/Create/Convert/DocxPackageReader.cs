using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace PdfEngine.Vector.Create;

/// <summary>
/// Reads the parts of a Word package with limits: the number of entries, the size of each part
/// and of all parts together, and the compression ratio (a "zip bomb" is refused before it is
/// expanded). Parts are XML read with DTDs prohibited and no resolver. Every failure is a
/// <see cref="FormatException"/>.
/// </summary>
internal sealed class DocxPackageReader : IDisposable
{
    private readonly ZipArchive _zip;
    private readonly PdfDocxConversionOptions _options;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private long _total;

    public DocxPackageReader(Stream stream, PdfDocxConversionOptions options)
    {
        _options = options;
        try
        {
            _zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (_zip.Entries.Count > options.MaxEntries)
                throw new FormatException($"The package has more than {options.MaxEntries} parts.");
            foreach (var entry in _zip.Entries) _entries.TryAdd(entry.FullName.TrimStart('/'), entry);
        }
        catch (InvalidDataException ex)
        {
            throw new FormatException("The file is not a Word document: it is not a valid ZIP package.", ex);
        }
    }

    public bool Exists(string path) => _entries.ContainsKey(path);

    /// <summary>The bytes of a part, or null when there is none.</summary>
    public byte[]? Read(string path)
    {
        if (!_entries.TryGetValue(path.TrimStart('/'), out var entry)) return null;
        if (entry.Length > _options.MaxPartSize)
            throw new FormatException($"The part '{path}' is larger than {_options.MaxPartSize} bytes.");
        if (entry.Length > 1 << 20 && entry.CompressedLength > 0 && entry.Length / (double)entry.CompressedLength > _options.MaxCompressionRatio)
            throw new FormatException($"The part '{path}' is compressed more than {_options.MaxCompressionRatio}:1, which is refused as a likely ZIP bomb.");
        try
        {
            using var source = entry.Open();
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            long limit = Math.Min(_options.MaxPartSize, _options.MaxTotalSize - _total);
            int n;
            while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (ms.Length + n > limit)
                    throw new FormatException(ms.Length + n > _options.MaxPartSize
                        ? $"The part '{path}' expands to more than {_options.MaxPartSize} bytes."
                        : $"The package expands to more than {_options.MaxTotalSize} bytes.");
                ms.Write(buffer, 0, n);
            }
            _total += ms.Length;
            return ms.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new FormatException($"The part '{path}' is damaged.", ex);
        }
    }

    /// <summary>A part read as XML, or null when there is none.</summary>
    public XDocument? Xml(string path)
    {
        var bytes = Read(path);
        if (bytes == null) return null;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = _options.MaxPartSize,
            MaxCharactersFromEntities = 1024,
        };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"The part '{path}' is not well-formed XML: {ex.Message}", ex);
        }
    }

    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>The internal relationships of a part: id to (type, resolved part path).</summary>
    public Dictionary<string, (string Type, string Target)> Relationships(string partPath)
    {
        int slash = partPath.LastIndexOf('/');
        string dir = slash < 0 ? "" : partPath[..(slash + 1)];
        string relsPath = dir + "_rels/" + partPath[(slash + 1)..] + ".rels";
        var map = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var xml = Xml(relsPath);
        if (xml?.Root == null) return map;
        foreach (var r in xml.Root.Elements(Rel + "Relationship"))
        {
            if (string.Equals((string?)r.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) continue;
            string? id = (string?)r.Attribute("Id"), target = (string?)r.Attribute("Target");
            if (id == null || target == null) continue;
            map.TryAdd(id, ((string?)r.Attribute("Type") ?? "", Resolve(dir, target)));
        }
        return map;
    }

    /// <summary>A relationship target resolved against the folder of its source part.</summary>
    public static string Resolve(string dir, string target)
    {
        target = Uri.UnescapeDataString(target.Replace('\\', '/'));
        var parts = new List<string>();
        foreach (string p in ((target.StartsWith('/') ? "" : dir) + target).Split('/'))
        {
            if (p.Length == 0 || p == ".") continue;
            if (p == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(p);
        }
        return string.Join('/', parts);
    }

    public void Dispose() => _zip.Dispose();
}
