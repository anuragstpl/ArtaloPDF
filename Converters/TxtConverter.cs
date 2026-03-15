using System.Text;
using ArtaloPDF.Fonts;
using ArtaloPDF.Layout;

namespace ArtaloPDF.Converters;

/// <summary>Converts plain-text (.txt) files to PDF layout pages.</summary>
public sealed class TxtConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".txt" };

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        // ── 1. Read and decode ────────────────────────────────────────────────
        byte[] raw = File.ReadAllBytes(inputPath);
        string text = DetectAndDecode(raw);

        // ── 2. Split into lines ───────────────────────────────────────────────
        string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);

        // ── 3. Group into paragraphs (runs of non-empty lines) ────────────────
        var paragraphs = new List<string>();
        var currentPara = new StringBuilder();
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                if (currentPara.Length > 0)
                {
                    paragraphs.Add(currentPara.ToString());
                    currentPara.Clear();
                }
                // Empty line signals paragraph break — add empty marker so
                // the renderer inserts vertical space.
                paragraphs.Add(string.Empty);
            }
            else
            {
                if (currentPara.Length > 0)
                    currentPara.Append(' ');
                currentPara.Append(line.TrimEnd());
            }
        }
        if (currentPara.Length > 0)
            paragraphs.Add(currentPara.ToString());

        // ── 4. Layout constants ───────────────────────────────────────────────
        string fontFamily  = options.DefaultFontFamily;
        float  fontSize    = options.DefaultFontSizePt;
        string pdfFont     = FontMapper.Resolve(fontFamily, bold: false, italic: false);

        float pageW        = options.PageWidthPt;
        float pageH        = options.PageHeightPt;
        float marginTop    = options.MarginTopPt;
        float marginBottom = options.MarginBottomPt;
        float marginLeft   = options.MarginLeftPt;
        float contentWidth = pageW - marginLeft - options.MarginRightPt;

        float lineHeight   = AfmMetrics.GetLineHeight(pdfFont, fontSize) * 1.2f;
        float ascentPt     = AfmMetrics.GetAscentPt(pdfFont, fontSize);

        // ── 5. Paginate ───────────────────────────────────────────────────────
        var result = new ConversionResult();
        LayoutPage currentPage = NewPage(result, pageW, pageH);

        // Y starts near top of first page (baseline of first line)
        float y = pageH - marginTop - ascentPt;

        foreach (string para in paragraphs)
        {
            if (string.IsNullOrEmpty(para))
            {
                // Blank paragraph = extra vertical spacing
                y -= lineHeight;
                if (y < marginBottom)
                {
                    currentPage = NewPage(result, pageW, pageH);
                    y = pageH - marginTop - ascentPt;
                }
                continue;
            }

            // Word-wrap paragraph into visual lines
            var wrappedLines = WordWrap(para, pdfFont, fontSize, contentWidth);
            foreach (string wLine in wrappedLines)
            {
                if (y < marginBottom)
                {
                    currentPage = NewPage(result, pageW, pageH);
                    y = pageH - marginTop - ascentPt;
                }

                if (!string.IsNullOrEmpty(wLine))
                {
                    currentPage.Boxes.Add(new LayoutBox
                    {
                        Kind       = LayoutBoxKind.TextRun,
                        Text       = wLine,
                        FontName   = pdfFont,
                        FontSizePt = fontSize,
                        ColorHex   = "000000",
                        X          = marginLeft,
                        Y          = y,
                        Width      = AfmMetrics.MeasureString(wLine, pdfFont, fontSize)
                    });
                }
                y -= lineHeight;
            }
        }

        // Ensure at least one page
        if (result.Pages.Count == 0)
            NewPage(result, pageW, pageH);

        return result;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static LayoutPage NewPage(ConversionResult result, float w, float h)
    {
        var page = new LayoutPage
        {
            PageNumber = result.Pages.Count + 1,
            Width      = w,
            Height     = h
        };
        result.Pages.Add(page);
        return page;
    }

    /// <summary>
    /// Greedy word-wrap: split <paramref name="text"/> into lines that each fit
    /// within <paramref name="maxWidth"/> points.
    /// </summary>
    private static List<string> WordWrap(string text, string font, float fontSize, float maxWidth)
    {
        var lines = new List<string>();
        string[] words = text.Split(' ');

        var current = new StringBuilder();
        float currentWidth = 0f;
        float spaceWidth   = AfmMetrics.MeasureString(" ", font, fontSize);

        foreach (string word in words)
        {
            if (string.IsNullOrEmpty(word)) continue;

            float wordWidth = AfmMetrics.MeasureString(word, font, fontSize);

            if (current.Length == 0)
            {
                // First word on line — always add even if wider than maxWidth
                current.Append(word);
                currentWidth = wordWidth;
            }
            else
            {
                float neededWidth = currentWidth + spaceWidth + wordWidth;
                if (neededWidth <= maxWidth)
                {
                    current.Append(' ').Append(word);
                    currentWidth = neededWidth;
                }
                else
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    current.Append(word);
                    currentWidth = wordWidth;
                }
            }
        }

        if (current.Length > 0)
            lines.Add(current.ToString());

        if (lines.Count == 0)
            lines.Add(string.Empty);

        return lines;
    }

    /// <summary>Detect BOM and return decoded string.</summary>
    private static string DetectAndDecode(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return Encoding.UTF8.GetString(data, 3, data.Length - 3);

        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);   // UTF-16 LE

        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2); // UTF-16 BE

        // No BOM — try UTF-8, fall back to Latin-1
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                       .GetString(data);
        }
        catch
        {
            return Encoding.Latin1.GetString(data);
        }
    }
}
