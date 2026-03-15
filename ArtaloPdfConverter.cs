using ArtaloPDF.Converters;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;
using ArtaloPDF.Pdf;

namespace ArtaloPDF;

/// <summary>
/// Entry point for the ArtaloPDF class library.
/// Provides methods to convert documents to PDF and to merge PDF documents.
/// </summary>
public static class ArtaloPdfConverter
{
    // ── Convert ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Converts a single file to a PDF and returns the raw PDF bytes.
    /// </summary>
    /// <param name="inputFilePath">Path to the source file (.docx, .doc, .xlsx, .xls, .pptx, .ppt, .txt, .html, .htm, .jpg, .png, .bmp, .gif).</param>
    /// <param name="options">Optional page layout options. Uses A4 portrait with 1-inch margins when null.</param>
    /// <returns>A byte array containing the complete PDF document.</returns>
    /// <exception cref="NotSupportedException">Thrown when the file extension is not supported.</exception>
    /// <exception cref="FileNotFoundException">Thrown when the input file does not exist.</exception>
    public static byte[] ConvertToPdf(string inputFilePath, ConversionOptions? options = null)
    {
        EnsureFileExists(inputFilePath);
        var converter = GetRequiredConverter(inputFilePath);
        var result    = converter.Convert(inputFilePath, options ?? new ConversionOptions());
        return RenderPdf(result.Pages, result.Document);
    }

    /// <summary>
    /// Converts a single file to a PDF and writes it to the given output path.
    /// </summary>
    public static void ConvertToPdf(string inputFilePath, string outputPdfPath, ConversionOptions? options = null)
    {
        var bytes = ConvertToPdf(inputFilePath, options);
        File.WriteAllBytes(outputPdfPath, bytes);
    }

    /// <summary>
    /// Converts a single file to a PDF and writes it to the provided stream.
    /// </summary>
    public static void ConvertToPdf(string inputFilePath, Stream outputStream, ConversionOptions? options = null)
    {
        var bytes = ConvertToPdf(inputFilePath, options);
        outputStream.Write(bytes, 0, bytes.Length);
    }

    // ── Merge ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Merges multiple PDF byte arrays into a single PDF document.
    /// Each input PDF was previously produced by <see cref="ConvertToPdf"/> or by this library.
    /// </summary>
    /// <param name="pdfDocuments">The PDF documents to merge, in order.</param>
    /// <returns>A byte array containing the merged PDF.</returns>
    public static byte[] MergePdfs(IEnumerable<byte[]> pdfDocuments)
    {
        ArgumentNullException.ThrowIfNull(pdfDocuments);
        var list = pdfDocuments.ToList();
        if (list.Count == 0) throw new ArgumentException("At least one PDF document is required.", nameof(pdfDocuments));
        if (list.Count == 1) return list[0];
        return PdfMerger.Merge(list);
    }

    /// <summary>
    /// Merges multiple PDF files from disk into a single PDF document.
    /// </summary>
    /// <param name="pdfFilePaths">Paths to the PDF files to merge, in order.</param>
    /// <returns>A byte array containing the merged PDF.</returns>
    public static byte[] MergePdfFiles(IEnumerable<string> pdfFilePaths)
    {
        ArgumentNullException.ThrowIfNull(pdfFilePaths);
        var docs = pdfFilePaths.Select(p =>
        {
            if (!File.Exists(p)) throw new FileNotFoundException($"PDF file not found: {p}", p);
            return File.ReadAllBytes(p);
        }).ToList();
        return MergePdfs(docs);
    }

    /// <summary>
    /// Merges multiple PDF files from disk into a single PDF and writes it to the output path.
    /// </summary>
    public static void MergePdfFiles(IEnumerable<string> pdfFilePaths, string outputPdfPath)
    {
        var bytes = MergePdfFiles(pdfFilePaths);
        File.WriteAllBytes(outputPdfPath, bytes);
    }

    // ── Convert and Merge (one-shot) ──────────────────────────────────────────

    /// <summary>
    /// Converts multiple source files (of any supported format) and merges them into one PDF document.
    /// Files are appended in the order provided. Each file may have a different format.
    /// </summary>
    /// <param name="inputFilePaths">Paths to the source files to convert and merge.</param>
    /// <param name="options">Optional page layout options applied to all conversions.</param>
    /// <returns>A byte array containing the merged PDF.</returns>
    public static byte[] ConvertAndMerge(IEnumerable<string> inputFilePaths, ConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputFilePaths);
        var paths = inputFilePaths.ToList();
        if (paths.Count == 0) throw new ArgumentException("At least one input file is required.", nameof(inputFilePaths));

        var opts        = options ?? new ConversionOptions();
        var allPages    = new List<LayoutPage>();
        var mergedDoc   = new Document();
        int pageOffset  = 0;

        foreach (var path in paths)
        {
            EnsureFileExists(path);
            var converter = GetRequiredConverter(path);
            var result    = converter.Convert(path, opts);

            // Renumber pages sequentially across all documents
            foreach (var page in result.Pages)
            {
                var rePage = new LayoutPage
                {
                    PageNumber = ++pageOffset,
                    Width      = page.Width,
                    Height     = page.Height,
                };
                rePage.Boxes.AddRange(page.Boxes);
                allPages.Add(rePage);
            }

            // Merge media (images, etc.) from each document into the combined doc
            foreach (var kv in result.Document.MediaById)
                mergedDoc.MediaById.TryAdd(kv.Key, kv.Value);
            foreach (var kv in result.Document.MediaByRelId)
                mergedDoc.MediaByRelId.TryAdd(kv.Key, kv.Value);
        }

        return RenderPdf(allPages, mergedDoc);
    }

    /// <summary>
    /// Converts multiple source files and merges them into one PDF, writing the result to disk.
    /// </summary>
    public static void ConvertAndMerge(IEnumerable<string> inputFilePaths, string outputPdfPath, ConversionOptions? options = null)
    {
        var bytes = ConvertAndMerge(inputFilePaths, options);
        File.WriteAllBytes(outputPdfPath, bytes);
    }

    // ── Utilities ─────────────────────────────────────────────────────────────

    /// <summary>Returns the list of supported input file extensions.</summary>
    public static IReadOnlyList<string> SupportedExtensions => ConverterFactory.AllSupportedExtensions;

    /// <summary>Returns true if the given file extension is supported.</summary>
    public static bool IsSupported(string filePathOrExtension)
    {
        var ext = Path.GetExtension(filePathOrExtension);
        if (string.IsNullOrEmpty(ext)) ext = filePathOrExtension;
        return ConverterFactory.GetConverter(ext) is not null;
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private static void EnsureFileExists(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Input file not found: {path}", path);
    }

    private static IDocumentConverter GetRequiredConverter(string path)
    {
        var converter = ConverterFactory.GetConverter(path);
        if (converter is null)
        {
            var ext = Path.GetExtension(path);
            throw new NotSupportedException(
                $"Unsupported file format: '{ext}'. Supported: {string.Join(", ", ConverterFactory.AllSupportedExtensions)}");
        }
        return converter;
    }

    private static byte[] RenderPdf(List<LayoutPage> pages, Document document)
    {
        using var ms  = new MemoryStream();
        var writer    = new PdfWriter(document);
        writer.Write(pages, ms);
        return ms.ToArray();
    }
}
