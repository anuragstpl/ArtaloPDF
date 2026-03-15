using System.Text;
using ArtaloPDF.Fonts;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;
using ArtaloPDF.Ole2;

namespace ArtaloPDF.Converters;

/// <summary>Converts .doc (Word 97-2003 binary) to PDF via OLE2 + Word Binary Format parsing.</summary>
public sealed class DocConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".doc" };

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        try
        {
            using var cf      = CompoundFile.Open(inputPath);
            var wordDocStream = cf.ReadStream("WordDocument");
            if (wordDocStream is null)
                throw new InvalidDataException("Not a valid Word document: missing WordDocument stream.");

            // Validate FIB magic
            ushort wIdent = ReadUInt16(wordDocStream, 0);
            if (wIdent != 0xA5EC && wIdent != 0xA5DC)
                throw new InvalidDataException($"Not a valid Word document (wIdent=0x{wIdent:X4}).");

            // Determine which table stream (bit 9 of flags word at offset 10)
            ushort flags = ReadUInt16(wordDocStream, 10);
            string tableStreamName = (flags & 0x0200) != 0 ? "1Table" : "0Table";

            var tableStream = cf.ReadStream(tableStreamName);

            var paragraphs = ExtractParagraphs(wordDocStream, tableStream);
            return BuildResult(paragraphs, options);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[ArtaloPDF] .doc parse error: {ex.Message}. Attempting fallback.");
            return FallbackExtract(inputPath, options, ex.Message);
        }
    }

    // ── Text extraction ───────────────────────────────────────────────────────

    private static List<DocParagraph> ExtractParagraphs(byte[] wordDoc, byte[]? tableStream)
    {
        // Read FIB fields for Word97+
        // nFib at offset 2
        ushort nFib = ReadUInt16(wordDoc, 2);

        // Word97 FIB layout (nFib >= 193):
        // fcClx at offset 0x4C (76), lcbClx at offset 0x50 (80)
        uint fcClx  = 0, lcbClx = 0;
        if (wordDoc.Length > 84 && nFib >= 0x00C1)
        {
            fcClx  = ReadUInt32(wordDoc, 0x4C);
            lcbClx = ReadUInt32(wordDoc, 0x50);
        }

        // Try piece table extraction first
        if (tableStream is not null && fcClx > 0 && lcbClx > 0 && fcClx + lcbClx <= (uint)tableStream.Length)
        {
            try
            {
                var pieces = ParsePieceTable(tableStream, (int)fcClx, (int)lcbClx);
                if (pieces.Count > 0)
                    return PiecesToParagraphs(pieces, wordDoc);
            }
            catch { /* fall through to simple extraction */ }
        }

        // Fallback: simple text extraction from WordDocument stream
        return SimpleExtraction(wordDoc);
    }

    private sealed class TextPiece
    {
        public int  CpStart   { get; set; }
        public int  CpEnd     { get; set; }
        public int  FcOffset  { get; set; }
        public bool Compressed{ get; set; }  // true = ANSI, false = UTF-16LE
    }

    private static List<TextPiece> ParsePieceTable(byte[] table, int fcClx, int lcbClx)
    {
        var pieces = new List<TextPiece>();
        int pos    = fcClx;
        int end    = fcClx + lcbClx;

        // Skip leading grpprl entries (type=1)
        while (pos < end && table[pos] == 1)
        {
            pos++;
            if (pos + 2 > end) return pieces;
            int grpLen = ReadUInt16(table, pos); pos += 2;
            pos += grpLen;
        }

        if (pos >= end || table[pos] != 2) return pieces; // not a piece table
        pos++; // skip type byte

        if (pos + 4 > end) return pieces;
        int n = (int)ReadUInt32(table, pos); pos += 4;

        // n+1 CP values
        int cpArrayStart = pos;
        int cpCount      = n + 1;
        if (pos + cpCount * 4 > end) return pieces;
        pos += cpCount * 4;

        // n PCD values (8 bytes each)
        for (int i = 0; i < n; i++)
        {
            if (pos + 8 > end) break;
            // PCD: 2-byte flags + 4-byte fc + 2-byte prm
            ushort pcdFlags  = ReadUInt16(table, pos);
            uint   fc        = ReadUInt32(table, pos + 2);
            pos += 8;

            int cpStart = (int)ReadUInt32(table, cpArrayStart + i * 4);
            int cpEnd   = (int)ReadUInt32(table, cpArrayStart + (i + 1) * 4);

            bool compressed = (fc & 0x40000000) != 0;
            int  fcOffset   = compressed ? (int)(fc & ~0x40000000) / 2 : (int)(fc & ~0x40000000);

            pieces.Add(new TextPiece
            {
                CpStart    = cpStart,
                CpEnd      = cpEnd,
                FcOffset   = fcOffset,
                Compressed = compressed
            });
        }

        return pieces;
    }

    private static List<DocParagraph> PiecesToParagraphs(List<TextPiece> pieces, byte[] wordDoc)
    {
        var sb = new StringBuilder();

        foreach (var piece in pieces)
        {
            int len = piece.CpEnd - piece.CpStart;
            if (len <= 0) continue;

            if (piece.Compressed)
            {
                // ANSI: 1 byte per char
                int byteCount = Math.Min(len, wordDoc.Length - piece.FcOffset);
                if (byteCount <= 0) continue;
                sb.Append(Encoding.GetEncoding(1252).GetString(wordDoc, piece.FcOffset, byteCount));
            }
            else
            {
                // UTF-16LE: 2 bytes per char
                int byteStart = piece.FcOffset * 2;
                if (byteStart < 0) byteStart = piece.FcOffset;
                int byteCount = Math.Min(len * 2, wordDoc.Length - byteStart);
                if (byteCount <= 0 || byteStart < 0 || byteStart >= wordDoc.Length) continue;
                sb.Append(Encoding.Unicode.GetString(wordDoc, byteStart, byteCount));
            }
        }

        return SplitToParagraphs(sb.ToString());
    }

    private static List<DocParagraph> SimpleExtraction(byte[] wordDoc)
    {
        // Try UTF-16LE first (common in Word97+)
        // Skip FIB (first 512+ bytes) and look for readable text
        // The text typically starts after the header in a complex location.
        // We'll try both encodings and pick the one with more printable chars.

        string text = "";
        try
        {
            // Try interpreting from byte 512 as UTF-16LE
            if (wordDoc.Length > 512)
            {
                string candidate = Encoding.Unicode.GetString(wordDoc, 512, wordDoc.Length - 512);
                int readable = candidate.Count(c => c >= 0x20 && c < 0xFFFD);
                if (readable > candidate.Length / 3)
                    text = candidate;
            }
        }
        catch { }

        if (string.IsNullOrEmpty(text))
        {
            // Fallback: try to extract any readable strings
            var sb = new StringBuilder();
            for (int i = 0; i < wordDoc.Length - 1; i += 2)
            {
                ushort ch = ReadUInt16(wordDoc, i);
                if (ch >= 0x0020 && ch < 0xFFFE)
                    sb.Append((char)ch);
                else if (ch == 0x000D || ch == 0x000A)
                    sb.Append('\n');
            }
            text = sb.ToString();
        }

        return SplitToParagraphs(text);
    }

    private static List<DocParagraph> SplitToParagraphs(string text)
    {
        var paras = new List<DocParagraph>();

        // Word paragraph mark = 0x000D, page break = 0x000C
        foreach (var line in text.Split(new[] { '\r', '\x0C' }))
        {
            string trimmed = line.Trim('\n', '\0').Replace("\x0B", " ");  // 0x0B = vertical tab/line break
            // Filter out binary garbage
            var clean = new StringBuilder();
            foreach (char c in trimmed)
            {
                if (c >= 0x20 && c < 0xFFFE || c == '\t') clean.Append(c);
                else if (c == 0x0A) clean.Append(' ');
            }
            paras.Add(new DocParagraph { Text = clean.ToString() });
        }

        return paras.Where(p => p.Text.Length > 0 || paras.IndexOf(p) == 0).ToList();
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    private sealed class DocParagraph
    {
        public string Text     { get; set; } = "";
        public bool   IsBold   { get; set; }
        public float  FontSize { get; set; } = 12f;
    }

    private static ConversionResult BuildResult(List<DocParagraph> paragraphs, ConversionOptions options)
    {
        float pageW = options.PageWidthPt;
        float pageH = options.PageHeightPt;
        float mT    = options.MarginTopPt;
        float mB    = options.MarginBottomPt;
        float mL    = options.MarginLeftPt;
        float mR    = options.MarginRightPt;
        float contentW = pageW - mL - mR;
        float startY   = pageH - mT;

        var pages   = new List<LayoutPage>();
        var page    = NewPage(pages, pageW, pageH);
        float curY  = startY;
        const string fontName = "Times-Roman";
        const float  fontSize = 12f;
        const float  lineH    = 14.4f; // 1.2× 12pt
        const float  paraGap  = 6f;

        foreach (var para in paragraphs)
        {
            if (string.IsNullOrWhiteSpace(para.Text))
            {
                curY -= paraGap;
                if (curY < mB + lineH) { page = NewPage(pages, pageW, pageH); curY = startY; }
                continue;
            }

            var words = para.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var lineWords = new List<string>();
            float lineW = 0f;

            foreach (var word in words)
            {
                float wordW = AfmMetrics.MeasureString(word + " ", fontName, fontSize);
                if (lineW + wordW > contentW && lineWords.Count > 0)
                {
                    EmitLine(page.Boxes, lineWords, mL, curY, fontName, fontSize);
                    lineWords.Clear(); lineW = 0f;
                    curY -= lineH;
                    if (curY < mB + lineH) { page = NewPage(pages, pageW, pageH); curY = startY; }
                }
                lineWords.Add(word);
                lineW += wordW;
            }

            if (lineWords.Count > 0)
            {
                EmitLine(page.Boxes, lineWords, mL, curY, fontName, fontSize);
                curY -= lineH;
                if (curY < mB + lineH) { page = NewPage(pages, pageW, pageH); curY = startY; }
            }

            curY -= paraGap;
        }

        if (pages.Count == 0) pages.Add(new LayoutPage { PageNumber = 1, Width = pageW, Height = pageH });
        return new ConversionResult { Pages = pages, Document = new Document() };
    }

    private static void EmitLine(List<LayoutBox> boxes, List<string> words,
        float x, float y, string font, float size)
    {
        float baseline = y - AfmMetrics.GetAscentPt(font, size);
        float cx = x;
        string text = string.Join(" ", words);
        float tw = AfmMetrics.MeasureString(text, font, size);
        boxes.Add(new LayoutBox
        {
            Kind = LayoutBoxKind.TextRun,
            Text = text, FontName = font, FontSizePt = size,
            ColorHex = "000000", X = cx, Y = baseline, Width = tw
        });
    }

    private static LayoutPage NewPage(List<LayoutPage> pages, float w, float h)
    {
        var p = new LayoutPage { PageNumber = pages.Count + 1, Width = w, Height = h };
        pages.Add(p);
        return p;
    }

    private static ConversionResult FallbackExtract(string inputPath, ConversionOptions options, string error)
    {
        var pages = new List<LayoutPage>();
        var page  = new LayoutPage { PageNumber = 1, Width = options.PageWidthPt, Height = options.PageHeightPt };
        pages.Add(page);

        float y = options.PageHeightPt - options.MarginTopPt - 20f;
        page.Boxes.Add(new LayoutBox
        {
            Kind = LayoutBoxKind.TextRun,
            Text = $"[Could not parse .doc file: {error}]",
            FontName = "Helvetica", FontSizePt = 10f,
            ColorHex = "CC0000", X = options.MarginLeftPt, Y = y, Width = 400f
        });

        return new ConversionResult { Pages = pages, Document = new Document() };
    }

    // ── Utilities ─────────────────────────────────────────────────────────────
    private static ushort ReadUInt16(byte[] d, int o)
        => (ushort)(d[o] | (d[o + 1] << 8));
    private static uint ReadUInt32(byte[] d, int o)
        => (uint)(d[o] | (d[o+1]<<8) | (d[o+2]<<16) | (d[o+3]<<24));
}
