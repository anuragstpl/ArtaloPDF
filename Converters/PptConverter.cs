using System.Text;
using ArtaloPDF.Fonts;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;
using ArtaloPDF.Ole2;

namespace ArtaloPDF.Converters;

/// <summary>Converts .ppt (PowerPoint 97-2003 binary) to PDF via OLE2 + PowerPoint binary record parsing.</summary>
public sealed class PptConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".ppt" };

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        try
        {
            using var cf = CompoundFile.Open(inputPath);
            var pptStream = cf.ReadStream("PowerPoint Document");
            if (pptStream is null)
                throw new InvalidDataException("Not a valid PowerPoint file: missing 'PowerPoint Document' stream.");

            var slides = ParseSlides(pptStream);
            return BuildResult(slides, options);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[ArtaloPDF] .ppt parse error: {ex.Message}. Using fallback.");
            return FallbackResult(inputPath, options, ex.Message);
        }
    }

    // ── Record types ──────────────────────────────────────────────────────────

    private const ushort RT_Document         = 1000;
    private const ushort RT_Slide            = 1006;
    private const ushort RT_Notes            = 1008;
    private const ushort RT_SlideListWithText= 4080;
    private const ushort RT_SlidePersistAtom = 1011;
    private const ushort RT_TextCharsAtom    = 4000;
    private const ushort RT_TextBytesAtom    = 4008;
    private const ushort RT_TextHeaderAtom   = 4001;
    private const ushort RT_CString         = 4026;
    private const ushort RT_StyleTextPropAtom= 4003;
    private const ushort RT_TxMasterStyleAtom= 4009;

    // ── Data model ────────────────────────────────────────────────────────────

    private sealed class PptSlide
    {
        public List<PptTextBlock> TextBlocks { get; } = new();
    }

    private sealed class PptTextBlock
    {
        public int    TextType { get; set; }   // 0=title, 1=body, 2=notes, etc.
        public string Text     { get; set; } = "";
    }

    // ── Parsing ───────────────────────────────────────────────────────────────

    private static List<PptSlide> ParseSlides(byte[] data)
    {
        var slides = new List<PptSlide>();

        // First pass: find SlideListWithText containers (type 4080) which contain
        // all slide text grouped by type. This is the most reliable approach.
        int pos = 0;
        while (pos + 8 <= data.Length)
        {
            (ushort recType, uint recLen, int headerEnd) = ReadRecordHeader(data, pos);

            if (recType == RT_SlideListWithText)
            {
                ParseSlideListWithText(data, headerEnd, (int)(headerEnd + recLen), slides);
                // After finding SlideListWithText, we still scan for more
            }

            // Advance: if container (recLen could be 0 with child records inside)
            // We need to walk sequentially; containers have their body included in recLen
            if (recLen == 0)
                pos = headerEnd;
            else
                pos = headerEnd + (int)Math.Min(recLen, (uint)(data.Length - headerEnd));
        }

        // If no slides found via SlideListWithText, fall back to scanning for Slide containers
        if (slides.Count == 0)
            ParseSlidesDirectly(data, slides);

        return slides;
    }

    private static void ParseSlideListWithText(byte[] data, int start, int end, List<PptSlide> slides)
    {
        // SlideListWithText groups text into runs of (SlidePersistAtom + text atoms)
        // Each group corresponds to one slide's text of a given type (titles, bodies, etc.)
        // We collect them all by slide index.

        // Structure: multiple (SlidePersistAtom atom + text records...)
        // The text type is in the preceding TextHeaderAtom or the SlidePersistAtom.
        // Simplest approach: collect all text blocks and assign to slides by order.

        var groups = new List<(int slideIndex, int textType, string text)>();
        int pos = start;
        int currentSlideIndex = -1;
        int currentTextType   = 1; // default body

        while (pos + 8 <= end && pos + 8 <= data.Length)
        {
            (ushort recType, uint recLen, int hEnd) = ReadRecordHeader(data, pos);
            int bodyEnd = (int)Math.Min((long)hEnd + recLen, Math.Min(end, data.Length));

            switch (recType)
            {
                case RT_SlidePersistAtom:
                    // 4 bytes: persistIdRef, 4 bytes: flags, 4 bytes: slideIndex
                    if (hEnd + 12 <= data.Length)
                    {
                        int idx = ReadInt32(data, hEnd + 8);
                        currentSlideIndex = idx >= 0 ? idx : groups.Count;
                    }
                    else
                        currentSlideIndex++;
                    currentTextType = 1;
                    break;

                case RT_TextHeaderAtom:
                    if (hEnd + 4 <= data.Length)
                        currentTextType = ReadInt32(data, hEnd);
                    break;

                case RT_TextCharsAtom:
                {
                    int len = bodyEnd - hEnd;
                    if (len > 0 && hEnd + len <= data.Length)
                    {
                        string text = CleanText(Encoding.Unicode.GetString(data, hEnd, len & ~1));
                        if (!string.IsNullOrWhiteSpace(text))
                            groups.Add((currentSlideIndex, currentTextType, text));
                    }
                    break;
                }

                case RT_TextBytesAtom:
                {
                    int len = bodyEnd - hEnd;
                    if (len > 0 && hEnd + len <= data.Length)
                    {
                        string text = CleanText(Encoding.GetEncoding(1252).GetString(data, hEnd, len));
                        if (!string.IsNullOrWhiteSpace(text))
                            groups.Add((currentSlideIndex, currentTextType, text));
                    }
                    break;
                }

                case RT_CString:
                {
                    int len = bodyEnd - hEnd;
                    if (len > 0 && hEnd + len <= data.Length)
                    {
                        // CString stores title/name as UTF-16LE
                        string text = CleanText(Encoding.Unicode.GetString(data, hEnd, len & ~1));
                        if (!string.IsNullOrWhiteSpace(text))
                            groups.Add((currentSlideIndex, 0 /* title */, text));
                    }
                    break;
                }
            }

            if (recLen == 0)
                pos = hEnd;
            else
                pos = bodyEnd;
        }

        // Build slide list from groups
        // Determine max slide index
        if (groups.Count == 0) return;

        int maxIdx = groups.Max(g => g.slideIndex);
        // Ensure slides list is large enough
        while (slides.Count <= maxIdx)
            slides.Add(new PptSlide());

        foreach (var (slideIndex, textType, text) in groups)
        {
            int si = slideIndex >= 0 ? slideIndex : 0;
            if (si >= slides.Count) si = slides.Count - 1;
            slides[si].TextBlocks.Add(new PptTextBlock { TextType = textType, Text = text });
        }
    }

    private static void ParseSlidesDirectly(byte[] data, List<PptSlide> slides)
    {
        // Scan for Slide container records (type=1006) at any depth
        int pos = 0;
        while (pos + 8 <= data.Length)
        {
            (ushort recType, uint recLen, int hEnd) = ReadRecordHeader(data, pos);

            if (recType == RT_Slide)
            {
                var slide = new PptSlide();
                int slideEnd = (int)Math.Min((long)hEnd + recLen, data.Length);
                ExtractTextFromContainer(data, hEnd, slideEnd, slide);
                if (slide.TextBlocks.Count > 0)
                    slides.Add(slide);
            }

            if (recLen == 0)
                pos = hEnd;
            else
                pos = hEnd + (int)Math.Min(recLen, (uint)(data.Length - hEnd));
        }
    }

    private static void ExtractTextFromContainer(byte[] data, int start, int end, PptSlide slide)
    {
        int pos = start;
        int currentTextType = 1;

        while (pos + 8 <= end && pos + 8 <= data.Length)
        {
            (ushort recType, uint recLen, int hEnd) = ReadRecordHeader(data, pos);
            int bodyEnd = (int)Math.Min((long)hEnd + recLen, Math.Min(end, data.Length));

            switch (recType)
            {
                case RT_TextHeaderAtom:
                    if (hEnd + 4 <= data.Length)
                        currentTextType = ReadInt32(data, hEnd);
                    break;

                case RT_TextCharsAtom:
                {
                    int len = bodyEnd - hEnd;
                    if (len > 0 && hEnd + len <= data.Length)
                    {
                        string text = CleanText(Encoding.Unicode.GetString(data, hEnd, len & ~1));
                        if (!string.IsNullOrWhiteSpace(text))
                            slide.TextBlocks.Add(new PptTextBlock { TextType = currentTextType, Text = text });
                    }
                    break;
                }

                case RT_TextBytesAtom:
                {
                    int len = bodyEnd - hEnd;
                    if (len > 0 && hEnd + len <= data.Length)
                    {
                        string text = CleanText(Encoding.GetEncoding(1252).GetString(data, hEnd, len));
                        if (!string.IsNullOrWhiteSpace(text))
                            slide.TextBlocks.Add(new PptTextBlock { TextType = currentTextType, Text = text });
                    }
                    break;
                }

                // Recurse into container records (version nibble != 0xF means atom)
                default:
                    if (recLen > 0 && IsContainer(data, pos))
                        ExtractTextFromContainer(data, hEnd, bodyEnd, slide);
                    break;
            }

            if (recLen == 0)
                pos = hEnd;
            else
                pos = bodyEnd;
        }
    }

    private static bool IsContainer(byte[] data, int pos)
    {
        if (pos + 2 > data.Length) return false;
        // Low nibble of first byte = version; 0xF means container
        return (data[pos] & 0x0F) == 0x0F;
    }

    private static (ushort recType, uint recLen, int headerEnd) ReadRecordHeader(byte[] data, int pos)
    {
        // Byte 0-1: version (low nibble) + instance (high 12 bits)
        // Byte 2-3: record type
        // Byte 4-7: record length
        ushort recType = ReadUInt16(data, pos + 2);
        uint   recLen  = ReadUInt32(data, pos + 4);
        return (recType, recLen, pos + 8);
    }

    private static string CleanText(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c == '\r' || c == '\n' || c == '\x0B' || c == '\x0C')
                sb.Append('\n');
            else if (c >= 0x20 && c < 0xFFFE)
                sb.Append(c);
            // skip control chars and BOM/replacement
        }
        return sb.ToString().Trim();
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    private static ConversionResult BuildResult(List<PptSlide> slides, ConversionOptions options)
    {
        float pageW    = options.PageWidthPt;
        float pageH    = options.PageHeightPt;
        float mT       = options.MarginTopPt;
        float mB       = options.MarginBottomPt;
        float mL       = options.MarginLeftPt;
        float mR       = options.MarginRightPt;
        float contentW = pageW - mL - mR;
        float startY   = pageH - mT;

        var pages = new List<LayoutPage>();

        if (slides.Count == 0)
        {
            pages.Add(new LayoutPage { PageNumber = 1, Width = pageW, Height = pageH });
            return new ConversionResult { Pages = pages, Document = new Document() };
        }

        foreach (var slide in slides)
        {
            var page  = new LayoutPage { PageNumber = pages.Count + 1, Width = pageW, Height = pageH };
            pages.Add(page);
            float curY = startY;

            // Separate title from body blocks
            var titleBlocks = slide.TextBlocks.Where(b => b.TextType == 0).ToList();
            var bodyBlocks  = slide.TextBlocks.Where(b => b.TextType != 0).ToList();

            // Render title blocks
            foreach (var block in titleBlocks)
            {
                const string titleFont = "Helvetica-Bold";
                const float  titleSize = 24f;
                const float  titleLineH = 28.8f;

                foreach (var line in block.Text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) { curY -= titleLineH * 0.5f; continue; }

                    curY = EmitWrappedText(page, trimmed, mL, curY, mB, contentW, pageW, pageH,
                                          titleFont, titleSize, titleLineH, pages);
                }
                curY -= 12f; // gap after title
            }

            // Divider line under title area (visual separator)
            if (titleBlocks.Count > 0 && bodyBlocks.Count > 0)
                curY -= 6f;

            // Render body blocks
            foreach (var block in bodyBlocks)
            {
                const string bodyFont  = "Helvetica";
                const float  bodySize  = 14f;
                const float  bodyLineH = 18f;

                foreach (var line in block.Text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) { curY -= bodyLineH * 0.4f; continue; }

                    // Bullet
                    string bulletText = "\u2022 " + trimmed;
                    curY = EmitWrappedText(page, bulletText, mL, curY, mB, contentW, pageW, pageH,
                                          bodyFont, bodySize, bodyLineH, pages);
                }
                curY -= 8f;
            }
        }

        if (pages.Count == 0) pages.Add(new LayoutPage { PageNumber = 1, Width = pageW, Height = pageH });
        return new ConversionResult { Pages = pages, Document = new Document() };
    }

    /// <summary>Emits word-wrapped text, starting new pages as needed. Returns updated curY.</summary>
    private static float EmitWrappedText(LayoutPage page, string text, float x, float curY,
        float mB, float contentW, float pageW, float pageH,
        string font, float fontSize, float lineH, List<LayoutPage> pages)
    {
        var words    = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lineWords = new List<string>();
        float lineW   = 0f;

        void Flush()
        {
            if (lineWords.Count == 0) return;
            float baseline = curY - AfmMetrics.GetAscentPt(font, fontSize);
            string joined  = string.Join(" ", lineWords);
            float tw       = AfmMetrics.MeasureString(joined, font, fontSize);
            page.Boxes.Add(new LayoutBox
            {
                Kind       = LayoutBoxKind.TextRun,
                Text       = joined,
                FontName   = font,
                FontSizePt = fontSize,
                ColorHex   = "000000",
                X          = x,
                Y          = baseline,
                Width      = tw
            });
            lineWords.Clear();
            lineW = 0f;
        }

        foreach (var word in words)
        {
            float wordW = AfmMetrics.MeasureString(word + " ", font, fontSize);
            if (lineW + wordW > contentW && lineWords.Count > 0)
            {
                Flush();
                curY -= lineH;
                if (curY < mB + lineH)
                {
                    page = NewPage(pages, pageW, pageH);
                    curY = pageH - 40f;
                }
            }
            lineWords.Add(word);
            lineW += wordW;
        }

        Flush();
        curY -= lineH;
        if (curY < mB + lineH)
        {
            page = NewPage(pages, pageW, pageH);
            curY = pageH - 40f;
        }

        return curY;
    }

    private static LayoutPage NewPage(List<LayoutPage> pages, float w, float h)
    {
        var p = new LayoutPage { PageNumber = pages.Count + 1, Width = w, Height = h };
        pages.Add(p);
        return p;
    }

    private static ConversionResult FallbackResult(string inputPath, ConversionOptions options, string error)
    {
        var page = new LayoutPage { PageNumber = 1, Width = options.PageWidthPt, Height = options.PageHeightPt };
        float y  = options.PageHeightPt - options.MarginTopPt - 20f;
        page.Boxes.Add(new LayoutBox
        {
            Kind       = LayoutBoxKind.TextRun,
            Text       = $"[Could not parse .ppt file: {error}]",
            FontName   = "Helvetica",
            FontSizePt = 10f,
            ColorHex   = "CC0000",
            X          = options.MarginLeftPt,
            Y          = y,
            Width      = 400f
        });
        return new ConversionResult { Pages = new List<LayoutPage> { page }, Document = new Document() };
    }

    // ── Utilities ─────────────────────────────────────────────────────────────
    private static ushort ReadUInt16(byte[] d, int o) => (ushort)(d[o] | (d[o + 1] << 8));
    private static uint   ReadUInt32(byte[] d, int o) => (uint)(d[o] | (d[o+1]<<8) | (d[o+2]<<16) | (d[o+3]<<24));
    private static int    ReadInt32 (byte[] d, int o) => d[o] | (d[o+1]<<8) | (d[o+2]<<16) | (d[o+3]<<24);
}
