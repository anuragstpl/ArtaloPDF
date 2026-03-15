using ArtaloPDF.Layout;
using ArtaloPDF.Reader;
using ArtaloPDF.Styles;

namespace ArtaloPDF.Converters;

/// <summary>Converts .docx (Office Open XML) files to PDF.</summary>
public sealed class DocxConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".docx" };

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        Console.Write("  [1/4] Parsing document...");
        using var pkg    = DocxPackage.Open(inputPath);
        var reader       = new DocxReader(pkg);
        var document     = reader.Parse();

        // Load theme
        foreach (var entry in pkg.ListAllEntries())
        {
            if (entry.Contains("theme", StringComparison.OrdinalIgnoreCase) && entry.EndsWith(".xml"))
            {
                var themeBytes = pkg.GetPartBytes(entry);
                ThemeReader.ParseTheme(document, themeBytes);
                break;
            }
        }
        Console.WriteLine($" done ({document.Body.Count} body elements, {document.Styles.Count} styles)");

        Console.Write("  [2/4] Resolving styles...");
        var styleResolver  = new StyleResolver(document);
        var numResolver    = new NumberingResolver(document);
        Console.WriteLine(" done");

        Console.Write("  [3/4] Computing layout...");
        var layoutEngine = new LayoutEngine(styleResolver, numResolver, document);
        var pages        = layoutEngine.Layout();
        Console.WriteLine($" done ({pages.Count} page{(pages.Count == 1 ? "" : "s")})");

        return new ConversionResult { Pages = pages, Document = document };
    }
}
