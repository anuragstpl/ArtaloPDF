using ArtaloPDF.Converters;
using ArtaloPDF.Pdf;
using ArtaloPDF.Reader;
using ArtaloPDF.Styles;

namespace ArtaloPDF;

internal static class Program
{
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--test")
        {
            string testDocx = Path.Combine(Path.GetTempPath(), "artalo_test.docx");
            string testPdf  = Path.Combine(Path.GetTempPath(), "artalo_test.pdf");
            File.WriteAllBytes(testDocx, TestDocxGenerator.Generate());
            Console.WriteLine($"Generated test DOCX: {testDocx}");
            args = new[] { testDocx, testPdf };
        }

        if (args.Length < 2)
        {
            Console.Error.WriteLine("ArtaloPDF — Pure .NET Document to PDF Converter");
            Console.Error.WriteLine("Usage: ArtaloPDF <input> <output.pdf>");
            Console.Error.WriteLine("       ArtaloPDF --test");
            Console.Error.WriteLine();
            Console.Error.WriteLine($"Supported formats: {string.Join(", ", ConverterFactory.AllSupportedExtensions)}");
            return 1;
        }

        string inputPath  = args[0];
        string outputPath = args[1];

        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"Error: Input file not found: {inputPath}");
            return 2;
        }

        try
        {
            var converter = ConverterFactory.GetConverter(inputPath);
            if (converter is null)
            {
                var ext = Path.GetExtension(inputPath);
                Console.Error.WriteLine($"Error: Unsupported file format: '{ext}'");
                Console.Error.WriteLine($"Supported: {string.Join(", ", ConverterFactory.AllSupportedExtensions)}");
                return 4;
            }

            Console.WriteLine($"Converting: {inputPath}");
            Console.WriteLine($"  Format: {Path.GetExtension(inputPath).ToUpperInvariant()}");

            var opts   = new ConversionOptions();
            var result = converter.Convert(inputPath, opts);

            Console.Write("  Writing PDF...");
            var pdfWriter = new PdfWriter(result.Document);
            using var outStream = File.Create(outputPath);
            pdfWriter.Write(result.Pages, outStream);
            outStream.Flush();
            Console.WriteLine(" done");

            long sizeKb = new FileInfo(outputPath).Length / 1024;
            Console.WriteLine($"\nOutput: {outputPath} ({sizeKb} KB, {result.Pages.Count} page{(result.Pages.Count == 1 ? "" : "s")})");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"\nError: {ex.Message}");
#if DEBUG
            Console.Error.WriteLine(ex.StackTrace);
#endif
            return 3;
        }
    }
}
