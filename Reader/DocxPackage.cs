using System.IO.Compression;
using System.Xml.Linq;

namespace ArtaloPDF.Reader;

/// <summary>Opens a DOCX (ZIP) and provides access to its parts.</summary>
internal sealed class DocxPackage : IDisposable
{
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);

    private DocxPackage(ZipArchive zip) => _zip = zip;

    public static DocxPackage Open(string path)
    {
        var stream = File.OpenRead(path);
        var zip    = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        return new DocxPackage(zip);
    }

    /// <summary>Returns the raw bytes of a ZIP entry, or null if not found.</summary>
    public byte[]? GetPartBytes(string entryName)
    {
        // Normalize: ZIP entries use forward slashes, strip leading slash
        entryName = entryName.TrimStart('/').Replace('\\', '/');

        if (_cache.TryGetValue(entryName, out var cached))
            return cached;

        var entry = _zip.GetEntry(entryName)
                 ?? _zip.Entries.FirstOrDefault(e =>
                        e.FullName.Equals(entryName, StringComparison.OrdinalIgnoreCase));

        if (entry is null) return null;

        using var ms = new MemoryStream();
        using var es = entry.Open();
        es.CopyTo(ms);
        var bytes = ms.ToArray();
        _cache[entryName] = bytes;
        return bytes;
    }

    /// <summary>Parses an XML part. Returns null if part not found.</summary>
    public XDocument? GetXml(string entryName)
    {
        var bytes = GetPartBytes(entryName);
        if (bytes is null) return null;
        using var ms = new MemoryStream(bytes);
        return XDocument.Load(ms, LoadOptions.None);
    }

    /// <summary>Lists all media entries (images) under word/media/.</summary>
    public IEnumerable<(string FullName, string FileName)> ListMediaEntries()
        => _zip.Entries
               .Where(e => e.FullName.StartsWith("word/media/", StringComparison.OrdinalIgnoreCase))
               .Select(e => (e.FullName, Path.GetFileName(e.FullName)));

    /// <summary>Lists all ZIP entry names (for debugging).</summary>
    public IEnumerable<string> ListAllEntries()
        => _zip.Entries.Select(e => e.FullName);

    public void Dispose() => _zip.Dispose();
}
