using System.Text;
using ArtaloPDF.Images;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;

namespace ArtaloPDF.Pdf;

/// <summary>Assembles a complete PDF 1.4 document from a list of LayoutPages.</summary>
internal sealed class PdfWriter
{
    private readonly Document           _doc;
    private readonly Dictionary<string, ProcessedImage> _images = new(StringComparer.OrdinalIgnoreCase);

    public PdfWriter(Document doc) => _doc = doc;

    public void Write(List<LayoutPage> pages, Stream output)
    {
        using var w    = new PdfStreamWriter(output);
        var xref       = new XrefTable();

        // Pre-process images
        foreach (var kv in _doc.MediaByRelId)
            ProcessImage(kv.Key, kv.Value);

        // ── Header ────────────────────────────────────────────────────────────
        w.WriteAscii("%PDF-1.4\n");
        w.WriteAscii("%\xE2\xE3\xCF\xD3\n");  // 4 bytes >= 128 signals binary file

        // ── Collect all fonts and images referenced across all pages ──────────
        // We need a single pass to know what resources exist before writing pages
        var allPageStreams  = new List<(PdfContentStream cs, byte[] streamBytes)>();
        var globalFonts     = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // resName → fontName
        var globalImages    = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // resName → relId

        foreach (var page in pages)
        {
            var cs = new PdfContentStream();
            cs.BeginPage();
            // LayoutEngine works in PDF coordinate space (Y-up, origin at bottom-left).
            // contentTop = pageHeight - marginTop is already in PDF Y coords.
            // No coordinate flip needed.
            cs.EmitBoxes(page.Boxes, page.Height);
            cs.EndPage();
            var bytes = cs.ToBytes();
            allPageStreams.Add((cs, bytes));

            foreach (var kv in cs.FontResources)
                globalFonts[kv.Key] = kv.Value;
            foreach (var kv in cs.ImageResources)
                globalImages[kv.Key] = kv.Value;
        }

        // ── Font objects ──────────────────────────────────────────────────────
        var fontObjNums = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in globalFonts)
        {
            int objNum = xref.AllocateAndRecord(w.Position);
            fontObjNums[kv.Key] = objNum;
            WriteFontObject(w, objNum, kv.Value);
        }

        // ── Image objects ─────────────────────────────────────────────────────
        var imageObjNums  = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var alphaMaskNums = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in globalImages)
        {
            var relId = kv.Value;
            if (!_images.TryGetValue(relId, out var img)) continue;

            // If image has alpha, write alpha mask first
            if (img.SoftMaskData is not null)
            {
                int maskNum = xref.AllocateAndRecord(w.Position);
                alphaMaskNums[kv.Key] = maskNum;
                WriteImageObject(w, maskNum, img.Width, img.Height, "/DeviceGray", 8,
                    "/FlateDecode", img.SoftMaskData, null);
            }

            int imgNum = xref.AllocateAndRecord(w.Position);
            imageObjNums[kv.Key] = imgNum;
            int? maskObjNum = alphaMaskNums.TryGetValue(kv.Key, out int mn) ? mn : null;
            WriteImageObject(w, imgNum, img.Width, img.Height, img.ColorSpace,
                img.BitsPerComponent, img.Filter, img.ImageData, maskObjNum);
        }

        // ── Page content streams and page objects ─────────────────────────────
        int pagesObjNum = xref.Allocate();  // will write later
        var pageObjNums = new List<int>();

        for (int pi = 0; pi < pages.Count; pi++)
        {
            var page = pages[pi];
            var (cs, streamBytes) = allPageStreams[pi];

            // Content stream object
            int contentObjNum = xref.AllocateAndRecord(w.Position);
            WriteStreamObject(w, contentObjNum, streamBytes);

            // Page object
            int pageObjNum = xref.AllocateAndRecord(w.Position);
            pageObjNums.Add(pageObjNum);

            WritePageObject(w, pageObjNum, pagesObjNum, page, contentObjNum,
                cs.FontResources, fontObjNums,
                cs.ImageResources, imageObjNums, alphaMaskNums);
        }

        // ── Page tree (Pages object) ──────────────────────────────────────────
        xref.RecordPosition(pagesObjNum, w.Position);
        WritePagesObject(w, pagesObjNum, pageObjNums);

        // ── Catalog ───────────────────────────────────────────────────────────
        int catalogObjNum = xref.AllocateAndRecord(w.Position);
        WriteCatalogObject(w, catalogObjNum, pagesObjNum);

        // ── Info dictionary ───────────────────────────────────────────────────
        int infoObjNum = xref.AllocateAndRecord(w.Position);
        WriteInfoObject(w, infoObjNum);

        // ── XRef table ───────────────────────────────────────────────────────
        long xrefOffset = xref.WriteTo(w);

        // ── Trailer ───────────────────────────────────────────────────────────
        w.WriteLine("trailer");
        w.WriteLine("<<");
        w.WriteLine($"/Size {xref.Count}");
        w.WriteLine($"/Root {catalogObjNum} 0 R");
        w.WriteLine($"/Info {infoObjNum} 0 R");
        w.WriteLine(">>");
        w.WriteLine($"startxref");
        w.WriteLine($"{xrefOffset}");
        w.WriteAscii("%%EOF\n");
    }

    // ── PDF object writers ────────────────────────────────────────────────────

    private static void WriteFontObject(PdfStreamWriter w, int objNum, string pdfFontName)
    {
        w.WriteLine($"{objNum} 0 obj");
        w.WriteLine("<<");
        w.WriteLine("/Type /Font");
        w.WriteLine("/Subtype /Type1");
        w.WriteLine($"/BaseFont /{pdfFontName}");
        // Use WinAnsiEncoding for Latin fonts; Symbol and ZapfDingbats use their own encoding
        if (pdfFontName != "Symbol" && pdfFontName != "ZapfDingbats")
            w.WriteLine("/Encoding /WinAnsiEncoding");
        w.WriteLine(">>");
        w.WriteLine("endobj");
    }

    private static void WriteImageObject(PdfStreamWriter w, int objNum,
        int width, int height, string colorSpace, int bitsPerComponent,
        string filter, byte[] imageData, int? softMaskObjNum)
    {
        w.WriteLine($"{objNum} 0 obj");
        w.WriteLine("<<");
        w.WriteLine("/Type /XObject");
        w.WriteLine("/Subtype /Image");
        w.WriteLine($"/Width {width}");
        w.WriteLine($"/Height {height}");
        w.WriteLine($"/ColorSpace {colorSpace}");
        w.WriteLine($"/BitsPerComponent {bitsPerComponent}");
        w.WriteLine($"/Filter {filter}");
        w.WriteLine($"/Length {imageData.Length}");
        if (softMaskObjNum.HasValue)
            w.WriteLine($"/SMask {softMaskObjNum.Value} 0 R");
        w.WriteLine(">>");
        w.WriteAscii("stream\r\n");
        w.WriteRaw(imageData);
        w.WriteAscii("\nendstream\n");
        w.WriteLine("endobj");
    }

    private static void WriteStreamObject(PdfStreamWriter w, int objNum, byte[] data)
    {
        w.WriteLine($"{objNum} 0 obj");
        w.WriteLine("<<");
        w.WriteLine($"/Length {data.Length}");
        w.WriteLine(">>");
        w.WriteAscii("stream\r\n");
        w.WriteRaw(data);
        w.WriteAscii("\nendstream\n");
        w.WriteLine("endobj");
    }

    private static void WritePageObject(PdfStreamWriter w, int pageObjNum, int pagesObjNum,
        LayoutPage page, int contentObjNum,
        Dictionary<string, string> fontResources,    // resName → fontName
        Dictionary<string, int>    fontObjNums,      // resName → objNum
        Dictionary<string, string> imageResources,   // resName → relId
        Dictionary<string, int>    imageObjNums,     // resName → objNum
        Dictionary<string, int>    alphaMaskNums)
    {
        w.WriteLine($"{pageObjNum} 0 obj");
        w.WriteLine("<<");
        w.WriteLine("/Type /Page");
        w.WriteLine($"/Parent {pagesObjNum} 0 R");
        w.WriteLine($"/MediaBox [0 0 {PdfStreamWriter.FormatFloat(page.Width)} {PdfStreamWriter.FormatFloat(page.Height)}]");

        // Resources
        w.WriteLine("/Resources <<");

        // Fonts
        if (fontResources.Count > 0)
        {
            w.WriteAscii("/Font <<");
            foreach (var kv in fontResources)
            {
                if (fontObjNums.TryGetValue(kv.Key, out int fn))
                    w.WriteAscii($" /{kv.Key} {fn} 0 R");
            }
            w.WriteLine(" >>");
        }

        // Images (XObjects)
        if (imageResources.Count > 0)
        {
            w.WriteAscii("/XObject <<");
            foreach (var kv in imageResources)
            {
                if (imageObjNums.TryGetValue(kv.Key, out int im))
                    w.WriteAscii($" /{kv.Key} {im} 0 R");
            }
            w.WriteLine(" >>");
        }

        w.WriteLine(">>"); // end Resources

        w.WriteLine($"/Contents {contentObjNum} 0 R");
        w.WriteLine(">>");
        w.WriteLine("endobj");
    }

    private static void WritePagesObject(PdfStreamWriter w, int pagesObjNum, List<int> pageObjNums)
    {
        w.WriteLine($"{pagesObjNum} 0 obj");
        w.WriteLine("<<");
        w.WriteLine("/Type /Pages");
        w.WriteAscii("/Kids [");
        foreach (int num in pageObjNums)
            w.WriteAscii($" {num} 0 R");
        w.WriteLine(" ]");
        w.WriteLine($"/Count {pageObjNums.Count}");
        w.WriteLine(">>");
        w.WriteLine("endobj");
    }

    private static void WriteCatalogObject(PdfStreamWriter w, int catalogObjNum, int pagesObjNum)
    {
        w.WriteLine($"{catalogObjNum} 0 obj");
        w.WriteLine("<<");
        w.WriteLine("/Type /Catalog");
        w.WriteLine($"/Pages {pagesObjNum} 0 R");
        w.WriteLine(">>");
        w.WriteLine("endobj");
    }

    private static void WriteInfoObject(PdfStreamWriter w, int infoObjNum)
    {
        w.WriteLine($"{infoObjNum} 0 obj");
        w.WriteLine("<<");
        w.WriteAscii("/Producer (ArtaloPDF - Pure .NET DOCX to PDF Engine)\n");
        w.WriteAscii($"/CreationDate (D:{DateTime.UtcNow:yyyyMMddHHmmss}Z)\n");
        w.WriteLine(">>");
        w.WriteLine("endobj");
    }

    // ── Image processing ──────────────────────────────────────────────────────

    private void ProcessImage(string relId, string mediaPath)
    {
        var bytes = _doc.MediaById.TryGetValue(System.IO.Path.GetFileName(mediaPath), out var b) ? b : null;
        if (bytes is null) return;

        var img = ImageProcessor.Process(bytes);
        if (img is not null)
            _images[relId] = img;
    }
}
