using System.Text;
using ArtaloPDF.Fonts;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;
using ArtaloPDF.Ole2;

namespace ArtaloPDF.Converters;

/// <summary>Converts .xls (Excel 97-2003, BIFF8) to PDF via OLE2 + BIFF record parsing.</summary>
public sealed class XlsConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".xls" };

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        try
        {
            using var cf = CompoundFile.Open(inputPath);
            var wbStream = cf.ReadStream("Workbook") ?? cf.ReadStream("Book");
            if (wbStream is null)
                throw new InvalidDataException("No Workbook stream found in .xls file.");

            var workbook = ParseBiff8(wbStream);
            return LayoutWorkbook(workbook, options);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[ArtaloPDF] .xls parse error: {ex.Message}");
            return ErrorPage(ex.Message, options);
        }
    }

    // ── BIFF8 parser ──────────────────────────────────────────────────────────

    private sealed class XlsCell
    {
        public int    Row     { get; set; }
        public int    Col     { get; set; }
        public string Value   { get; set; } = "";
        public bool   IsNum   { get; set; }
        public int    StyleIdx{ get; set; }
    }

    private sealed class XlsSheet
    {
        public string           Name    { get; set; } = "Sheet";
        public List<XlsCell>    Cells   { get; } = new();
        public Dictionary<int, float> ColWidths { get; } = new();
        public float            DefaultRowHeight { get; set; } = 12f;
    }

    private sealed class XlsWorkbook
    {
        public List<XlsSheet>   Sheets  { get; } = new();
        public List<string>     Sst     { get; } = new();
    }

    private static XlsWorkbook ParseBiff8(byte[] data)
    {
        var wb  = new XlsWorkbook();
        int pos = 0;

        // ── Workbook globals ──────────────────────────────────────────────────
        var sheetDefs = new List<(uint pos, string name)>();
        var sst       = wb.Sst;

        // Process workbook global stream
        while (pos + 4 <= data.Length)
        {
            ushort recType = ReadU16(data, pos);
            ushort recLen  = ReadU16(data, pos + 2);
            pos += 4;
            if (pos + recLen > data.Length) break;

            int recEnd = pos + recLen;

            switch (recType)
            {
                case 0x0085: // BOUNDSHEET
                {
                    if (recLen < 6) break;
                    uint sheetPos = ReadU32(data, pos);
                    // byte visibility = data[pos+4];
                    // byte type       = data[pos+5];
                    int nameLen = recLen > 6 ? data[pos + 6] : 0;
                    bool highByte = recLen > 7 && (data[pos + 7] & 1) != 0;
                    string name = "";
                    if (nameLen > 0 && pos + 8 + (highByte ? nameLen*2 : nameLen) <= recEnd)
                        name = highByte
                            ? Encoding.Unicode.GetString(data, pos + 8, nameLen * 2)
                            : Encoding.GetEncoding(1252).GetString(data, pos + 8, nameLen);
                    sheetDefs.Add((sheetPos, name.Length > 0 ? name : $"Sheet{sheetDefs.Count+1}"));
                    break;
                }

                case 0x00FC: // SST
                {
                    // 4-byte total + 4-byte unique + Unicode strings
                    if (recLen < 8) break;
                    int uniqueCount = (int)ReadU32(data, pos + 4);
                    // Collect this record + all CONTINUE records
                    var sstData = new List<byte>();
                    sstData.AddRange(data[pos..recEnd]);
                    // Look ahead for CONTINUE records
                    int lookahead = recEnd;
                    while (lookahead + 4 <= data.Length)
                    {
                        ushort nextType = ReadU16(data, lookahead);
                        if (nextType != 0x003C) break; // CONTINUE
                        ushort nextLen = ReadU16(data, lookahead + 2);
                        lookahead += 4;
                        sstData.AddRange(data[lookahead..(lookahead + nextLen)]);
                        lookahead += nextLen;
                    }
                    ParseSst(sstData.ToArray(), 8, uniqueCount, sst);
                    break;
                }

                case 0x000A: // EOF globals
                    goto doneGlobals;
            }

            pos = recEnd;
        }

        doneGlobals:

        // ── Parse each sheet ──────────────────────────────────────────────────
        foreach (var (sheetOffset, sheetName) in sheetDefs)
        {
            var sheet = new XlsSheet { Name = sheetName };
            wb.Sheets.Add(sheet);

            int sp = (int)sheetOffset;
            if (sp >= data.Length) continue;

            // Verify BOF
            if (sp + 4 > data.Length) continue;
            ushort bofType = ReadU16(data, sp);
            if (bofType != 0x0809) continue; // not a BOF
            ushort bofLen = ReadU16(data, sp + 2);
            sp += 4 + bofLen;

            while (sp + 4 <= data.Length)
            {
                ushort recType = ReadU16(data, sp);
                ushort recLen  = ReadU16(data, sp + 2);
                sp += 4;
                if (sp + recLen > data.Length) break;
                int rEnd = sp + recLen;

                switch (recType)
                {
                    case 0x000A: goto doneSheet; // EOF

                    case 0x00FD: // LABELSST
                        if (recLen >= 10)
                        {
                            int row = ReadU16(data, sp);
                            int col = ReadU16(data, sp + 2);
                            int ssi = (int)ReadU32(data, sp + 6);
                            string val = ssi >= 0 && ssi < sst.Count ? sst[ssi] : "";
                            sheet.Cells.Add(new XlsCell { Row=row, Col=col, Value=val });
                        }
                        break;

                    case 0x0203: // NUMBER
                        if (recLen >= 14)
                        {
                            int row = ReadU16(data, sp);
                            int col = ReadU16(data, sp + 2);
                            double val = BitConverter.ToDouble(data, sp + 6);
                            sheet.Cells.Add(new XlsCell { Row=row, Col=col, Value=FormatNumber(val), IsNum=true });
                        }
                        break;

                    case 0x027E: // RK
                        if (recLen >= 10)
                        {
                            int row = ReadU16(data, sp);
                            int col = ReadU16(data, sp + 2);
                            uint rk = ReadU32(data, sp + 6);
                            double val = DecodeRk(rk);
                            sheet.Cells.Add(new XlsCell { Row=row, Col=col, Value=FormatNumber(val), IsNum=true });
                        }
                        break;

                    case 0x00BD: // MULRK
                    {
                        int row      = ReadU16(data, sp);
                        int firstCol = ReadU16(data, sp + 2);
                        int lastCol  = ReadU16(data, rEnd - 2);
                        int rkOff    = sp + 4;
                        for (int col = firstCol; col <= lastCol && rkOff + 6 <= rEnd; col++, rkOff += 6)
                        {
                            uint rk  = ReadU32(data, rkOff + 2);
                            double v = DecodeRk(rk);
                            sheet.Cells.Add(new XlsCell { Row=row, Col=col, Value=FormatNumber(v), IsNum=true });
                        }
                        break;
                    }

                    case 0x0204: // LABEL (BIFF8 uses LABELSST, but handle old LABEL too)
                        if (recLen >= 8)
                        {
                            int row = ReadU16(data, sp);
                            int col = ReadU16(data, sp + 2);
                            // Skip XF, then Unicode string
                            int strLen = ReadU16(data, sp + 6);
                            bool hi    = recLen > 8 && (data[sp + 8] & 1) != 0;
                            int strOff = sp + 9;
                            string val = hi
                                ? (strOff + strLen*2 <= rEnd ? Encoding.Unicode.GetString(data, strOff, strLen*2) : "")
                                : (strOff + strLen   <= rEnd ? Encoding.GetEncoding(1252).GetString(data, strOff, strLen) : "");
                            sheet.Cells.Add(new XlsCell { Row=row, Col=col, Value=val });
                        }
                        break;

                    case 0x0006: // FORMULA
                        if (recLen >= 20)
                        {
                            int row = ReadU16(data, sp);
                            int col = ReadU16(data, sp + 2);
                            // Result is 8 bytes at sp+6; if bytes 6-7 are 0xFFFF, it's a special type
                            ushort typeCheck = ReadU16(data, sp + 12);
                            string val;
                            if (typeCheck == 0xFFFF)
                            {
                                byte fType = data[sp + 6];
                                val = fType == 1 ? (data[sp + 8] != 0 ? "TRUE" : "FALSE")
                                    : fType == 2 ? "#ERR" : "";
                            }
                            else
                            {
                                double dv = BitConverter.ToDouble(data, sp + 6);
                                val = FormatNumber(dv);
                            }
                            if (!string.IsNullOrEmpty(val))
                                sheet.Cells.Add(new XlsCell { Row=row, Col=col, Value=val, IsNum=true });
                        }
                        break;

                    case 0x007D: // COLINFO
                        if (recLen >= 6)
                        {
                            int firstC = ReadU16(data, sp);
                            int lastC  = ReadU16(data, sp + 2);
                            ushort wPts= ReadU16(data, sp + 4); // 1/256 of character width
                            float colPt= wPts / 256f * 7f; // approx 7pt per char
                            for (int c = firstC; c <= lastC; c++)
                                sheet.ColWidths[c] = Math.Max(4f, colPt);
                        }
                        break;

                    case 0x0055: // DEFROWHEIGHT
                        if (recLen >= 4)
                            sheet.DefaultRowHeight = ReadU16(data, sp + 2) / 20f; // twips to points
                        break;
                }

                sp = rEnd;
            }
            doneSheet:;
        }

        return wb;
    }

    private static void ParseSst(byte[] data, int start, int count, List<string> sst)
    {
        int pos = start;
        for (int i = 0; i < count && pos < data.Length; i++)
        {
            if (pos + 3 > data.Length) break;
            int   charCount = ReadU16(data, pos); pos += 2;
            byte  flags     = data[pos++];
            bool  highByte  = (flags & 1) != 0;
            bool  richText  = (flags & 8) != 0;
            bool  phonetic  = (flags & 4) != 0;

            int richCount = richText && pos + 2 <= data.Length ? ReadU16(data, pos) : 0;
            if (richText) pos += 2;
            int phonLen = phonetic && pos + 4 <= data.Length ? (int)ReadU32(data, pos) : 0;
            if (phonetic) pos += 4;

            int byteLen = charCount * (highByte ? 2 : 1);
            string s = "";
            if (pos + byteLen <= data.Length)
            {
                s = highByte
                    ? Encoding.Unicode.GetString(data, pos, byteLen)
                    : Encoding.GetEncoding(1252).GetString(data, pos, byteLen);
            }
            pos += byteLen;
            pos += richCount * 4; // rich text runs
            pos += phonLen;       // phonetic data

            sst.Add(s);
        }
    }

    private static double DecodeRk(uint rk)
    {
        bool div100 = (rk & 1) != 0;
        bool isInt  = (rk & 2) != 0;
        double val;
        if (isInt)
            val = (int)(rk >> 2); // signed 30-bit integer
        else
        {
            // IEEE 754 double: use top 30 bits of rk as top 30 bits of the double
            ulong bits = (ulong)(rk & ~3u) << 32;
            val = BitConverter.Int64BitsToDouble((long)bits);
        }
        return div100 ? val / 100.0 : val;
    }

    private static string FormatNumber(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "#NUM!";
        if (v == Math.Floor(v) && Math.Abs(v) < 1e15)
            return ((long)v).ToString();
        return v.ToString("G10", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    private static ConversionResult LayoutWorkbook(XlsWorkbook wb, ConversionOptions options)
    {
        var pages = new List<LayoutPage>();
        var doc   = new Document();

        foreach (var sheet in wb.Sheets)
            LayoutSheet(sheet, pages, options);

        if (pages.Count == 0)
            pages.Add(new LayoutPage { PageNumber=1, Width=options.PageWidthPt, Height=options.PageHeightPt });

        return new ConversionResult { Pages = pages, Document = doc };
    }

    private static void LayoutSheet(XlsSheet sheet, List<LayoutPage> pages, ConversionOptions opts)
    {
        if (sheet.Cells.Count == 0) return;

        int maxRow = sheet.Cells.Max(c => c.Row);
        int maxCol = sheet.Cells.Max(c => c.Col);

        float pageW    = opts.PageWidthPt;
        float pageH    = opts.PageHeightPt;
        float contentW = pageW - opts.MarginLeftPt - opts.MarginRightPt;
        float startY   = pageH - opts.MarginTopPt;
        float marginB  = opts.MarginBottomPt;

        // Build cell lookup
        var cellMap = new Dictionary<(int,int), XlsCell>();
        foreach (var c in sheet.Cells) cellMap[(c.Row, c.Col)] = c;

        // Column widths
        float defaultColW = maxCol >= 0 ? contentW / (maxCol + 1) : contentW;
        defaultColW = Math.Min(defaultColW, 80f);
        defaultColW = Math.Max(defaultColW, 25f);

        var colWidths = new float[maxCol + 1];
        for (int c = 0; c <= maxCol; c++)
            colWidths[c] = sheet.ColWidths.TryGetValue(c, out float cw) ? Math.Max(cw, 20f) : defaultColW;

        // Scale to fit page width
        float totalW = colWidths.Sum();
        if (totalW > contentW)
        {
            float scale = contentW / totalW;
            for (int c = 0; c <= maxCol; c++) colWidths[c] *= scale;
        }

        float rowH    = Math.Max(sheet.DefaultRowHeight, 12f);
        float fontSize= 8f;
        string font   = "Helvetica";

        // Sheet name header
        var page   = new LayoutPage { PageNumber = pages.Count+1, Width=pageW, Height=pageH };
        pages.Add(page);
        float curY = startY;

        // Sheet name
        page.Boxes.Add(new LayoutBox
        {
            Kind=LayoutBoxKind.TextRun, Text=sheet.Name,
            FontName="Helvetica-Bold", FontSizePt=10f, ColorHex="444444",
            X=opts.MarginLeftPt, Y=curY - AfmMetrics.GetAscentPt("Helvetica-Bold",10f), Width=200f
        });
        curY -= 16f;

        // Grid
        for (int row = 0; row <= maxRow; row++)
        {
            if (curY < marginB + rowH)
            {
                page = new LayoutPage { PageNumber=pages.Count+1, Width=pageW, Height=pageH };
                pages.Add(page);
                curY = startY;
            }

            float colX = opts.MarginLeftPt;
            for (int col = 0; col <= maxCol; col++)
            {
                float cw = colWidths[col];

                // Cell border
                page.Boxes.Add(new LayoutBox
                {
                    Kind=LayoutBoxKind.Rule,
                    RuleX1=colX, RuleY1=curY,
                    RuleX2=colX+cw, RuleY2=curY,
                    RuleWidth=0.3f, RuleColorHex="CCCCCC"
                });
                page.Boxes.Add(new LayoutBox
                {
                    Kind=LayoutBoxKind.Rule,
                    RuleX1=colX, RuleY1=curY-rowH,
                    RuleX2=colX, RuleY2=curY,
                    RuleWidth=0.3f, RuleColorHex="CCCCCC"
                });

                // Cell text
                if (cellMap.TryGetValue((row, col), out var cell) && !string.IsNullOrEmpty(cell.Value))
                {
                    string txt      = TruncateToFit(cell.Value, cw - 2f, font, fontSize);
                    float  textX    = cell.IsNum ? colX + cw - AfmMetrics.MeasureString(txt, font, fontSize) - 1f : colX + 1f;
                    float  baseline = curY - rowH + (rowH - fontSize) / 2f;
                    page.Boxes.Add(new LayoutBox
                    {
                        Kind=LayoutBoxKind.TextRun, Text=txt,
                        FontName=font, FontSizePt=fontSize, ColorHex="000000",
                        X=textX, Y=baseline, Width=AfmMetrics.MeasureString(txt,font,fontSize)
                    });
                }

                colX += cw;
            }
            // Close right border
            page.Boxes.Add(new LayoutBox
            {
                Kind=LayoutBoxKind.Rule,
                RuleX1=colX, RuleY1=curY-rowH,
                RuleX2=colX, RuleY2=curY,
                RuleWidth=0.3f, RuleColorHex="CCCCCC"
            });

            curY -= rowH;
        }
        // Bottom border
        page.Boxes.Add(new LayoutBox
        {
            Kind=LayoutBoxKind.Rule,
            RuleX1=opts.MarginLeftPt, RuleY1=curY,
            RuleX2=opts.MarginLeftPt + colWidths.Sum(), RuleY2=curY,
            RuleWidth=0.3f, RuleColorHex="CCCCCC"
        });
    }

    private static string TruncateToFit(string text, float maxW, string font, float size)
    {
        if (AfmMetrics.MeasureString(text, font, size) <= maxW) return text;
        while (text.Length > 1 && AfmMetrics.MeasureString(text + "…", font, size) > maxW)
            text = text[..^1];
        return text + "…";
    }

    private static ConversionResult ErrorPage(string msg, ConversionOptions opts)
    {
        var page = new LayoutPage { PageNumber=1, Width=opts.PageWidthPt, Height=opts.PageHeightPt };
        page.Boxes.Add(new LayoutBox
        {
            Kind=LayoutBoxKind.TextRun, Text=$"[.xls error: {msg}]",
            FontName="Helvetica", FontSizePt=10f, ColorHex="CC0000",
            X=opts.MarginLeftPt, Y=opts.PageHeightPt-opts.MarginTopPt-20f, Width=400f
        });
        return new ConversionResult { Pages=new List<LayoutPage>{page}, Document=new Document() };
    }

    private static ushort ReadU16(byte[] d, int o) => (ushort)(d[o] | (d[o+1] << 8));
    private static uint   ReadU32(byte[] d, int o) => (uint)(d[o] | (d[o+1]<<8) | (d[o+2]<<16) | (d[o+3]<<24));
}
