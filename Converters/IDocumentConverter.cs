using ArtaloPDF.Layout;
using ArtaloPDF.Model;

namespace ArtaloPDF.Converters;

/// <summary>
/// Result of a conversion: positioned pages + optional Document model
/// (for PdfWriter image lookup).
/// </summary>
public sealed class ConversionResult
{
    public List<LayoutPage> Pages    { get; init; } = new();
    public Document         Document { get; init; } = new();
}

/// <summary>Interface all format converters must implement.</summary>
public interface IDocumentConverter
{
    /// <summary>File extensions this converter handles (lower-case, with dot).</summary>
    IReadOnlyList<string> SupportedExtensions { get; }

    /// <summary>Convert the input file to a ConversionResult (pages + document).</summary>
    ConversionResult Convert(string inputPath, ConversionOptions options);
}

public sealed class ConversionOptions
{
    public float PageWidthPt    { get; set; } = 612f;   // Letter width
    public float PageHeightPt   { get; set; } = 792f;   // Letter height
    public float MarginTopPt    { get; set; } = 72f;
    public float MarginBottomPt { get; set; } = 72f;
    public float MarginLeftPt   { get; set; } = 72f;
    public float MarginRightPt  { get; set; } = 72f;
    public float DefaultFontSizePt { get; set; } = 12f;
    public string DefaultFontFamily{ get; set; } = "Times New Roman";
}
