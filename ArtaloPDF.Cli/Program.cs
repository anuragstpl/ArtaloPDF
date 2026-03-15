using ArtaloPDF;
using ArtaloPDF.Converters;
using ArtaloPDF.Reader;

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

        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        // ── Merge mode: ArtaloPDF.Cli merge out.pdf a.pdf b.pdf c.pdf ──────────
        if (args[0].Equals("merge", StringComparison.OrdinalIgnoreCase) && args.Length >= 3)
        {
            string outputPath = args[1];
            var    inputs     = args.Skip(2).ToArray();

            try
            {
                Console.WriteLine($"Merging {inputs.Length} PDF file(s) into: {outputPath}");
                ArtaloPdfConverter.MergePdfFiles(inputs, outputPath);
                long sizeKb = new FileInfo(outputPath).Length / 1024;
                Console.WriteLine($"Done. Output: {outputPath} ({sizeKb} KB)");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Merge error: {ex.Message}");
                return 3;
            }
        }

        // ── Convert-and-merge: multiple inputs, single output ─────────────────
        if (args.Length > 2)
        {
            string outputPath = args[^1];   // last arg = output
            var    inputs     = args[..^1]; // all but last = inputs

            try
            {
                Console.WriteLine($"Converting and merging {inputs.Length} file(s) into: {outputPath}");
                ArtaloPdfConverter.ConvertAndMerge(inputs, outputPath);
                long sizeKb = new FileInfo(outputPath).Length / 1024;
                Console.WriteLine($"Done. Output: {outputPath} ({sizeKb} KB)");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 3;
            }
        }

        // ── Single file conversion ─────────────────────────────────────────────
        if (args.Length < 2)
        {
            PrintUsage();
            return 1;
        }

        string inputPath  = args[0];
        string outPath    = args[1];

        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"Error: Input file not found: {inputPath}");
            return 2;
        }

        try
        {
            Console.WriteLine($"Converting: {inputPath}  →  {outPath}");
            ArtaloPdfConverter.ConvertToPdf(inputPath, outPath);
            long sizeKb = new FileInfo(outPath).Length / 1024;
            Console.WriteLine($"Done. ({sizeKb} KB)");
            return 0;
        }
        catch (NotSupportedException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 4;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
#if DEBUG
            Console.Error.WriteLine(ex.StackTrace);
#endif
            return 3;
        }
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("ArtaloPDF — Pure .NET Document-to-PDF Converter");
        Console.Error.WriteLine();
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  Convert one file:            ArtaloPDF <input> <output.pdf>");
        Console.Error.WriteLine("  Convert & merge many files:  ArtaloPDF <in1> <in2> ... <output.pdf>");
        Console.Error.WriteLine("  Merge existing PDFs:         ArtaloPDF merge <output.pdf> <a.pdf> <b.pdf> ...");
        Console.Error.WriteLine("  Self-test:                   ArtaloPDF --test");
        Console.Error.WriteLine();
        Console.Error.WriteLine($"Supported input formats: {string.Join(", ", ArtaloPdfConverter.SupportedExtensions)}");
    }
}
