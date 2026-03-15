namespace ArtaloPDF.Converters;

/// <summary>Routes input files to the correct converter by extension.</summary>
public static class ConverterFactory
{
    private static readonly List<IDocumentConverter> _converters = new()
    {
        new DocxConverter(),
        new TxtConverter(),
        new HtmlConverter(),
        new ImageConverter(),
        new XlsxConverter(),
        new PptxConverter(),
        new XlsConverter(),
        new DocConverter(),
        new PptConverter(),
    };

    public static IDocumentConverter? GetConverter(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return _converters.FirstOrDefault(c => c.SupportedExtensions.Contains(ext));
    }

    public static IReadOnlyList<string> AllSupportedExtensions
        => _converters.SelectMany(c => c.SupportedExtensions).ToList();
}
