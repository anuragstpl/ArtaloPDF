using System.IO.Compression;
using System.Xml.Linq;
using ArtaloPDF.Fonts;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;

namespace ArtaloPDF.Converters;

/// <summary>Converts .xlsx (Excel Open XML) files to PDF layout pages.</summary>
public sealed class XlsxConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".xlsx" };

    // ── Namespace constants ────────────────────────────────────────────────────
    private static readonly XNamespace _ns  = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace _r   = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace _rel = "http://schemas.openxmlformats.org/package/2006/relationships";

    // ── Layout constants ───────────────────────────────────────────────────────
    private const float DefaultColWidthPt  = 64f;
    private const float DefaultRowHeightPt = 15f;
    private const float HeaderRowHeightPt  = 14f;
    private const float GridLineWidthPt    = 0.5f;
    private const float CellPaddingPt      = 2f;
    private const float SpreadsheetFontSizePt  = 9f;
    private const float SheetHeaderFontSizePt  = 8f;
    private const string GridColorHex      = "E2E8F0";   // light slate, very subtle
    private const string ChromeBgHex       = "F1F5F9";   // single soothing background for all chrome
    private const string ChromeFgHex       = "334155";   // dark slate text on light chrome
    // Kept for backward-compat references below
    private const string HeaderBgColorHex  = ChromeBgHex;
    private const string SheetHeaderBgHex  = ChromeBgHex;
    private const string SheetHeaderFgHex  = ChromeFgHex;

    // ── Internal style model ──────────────────────────────────────────────────
    private sealed class XfStyle
    {
        public bool   Bold       { get; set; }
        public bool   Italic     { get; set; }
        public float  FontSizePt { get; set; } = SpreadsheetFontSizePt;
        public string ColorHex   { get; set; } = "000000";
        public string? BgColorHex{ get; set; }
        public bool   WrapText   { get; set; }
        public string Alignment  { get; set; } = "general"; // left, right, center, general
        public int    NumFmtId   { get; set; }
    }

    // ── Internal cell model ───────────────────────────────────────────────────
    private sealed class CellData
    {
        public string Value    { get; set; } = string.Empty;
        public bool   IsNumber { get; set; }
        public int    StyleIdx { get; set; }
        public int    ColSpan  { get; set; } = 1;
        public int    RowSpan  { get; set; } = 1;
        public bool   IsMergeChild { get; set; } // covered by a merge, don't render
    }

    // ── Public entry point ────────────────────────────────────────────────────
    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        var document = new Document();
        var pages    = new List<LayoutPage>();

        using var zip = ZipFile.OpenRead(inputPath);

        // Step 1: Parse workbook
        var (sheetNames, sheetRIds) = ParseWorkbook(zip);
        if (sheetNames.Count == 0)
            return new ConversionResult { Pages = pages, Document = document };

        // Step 2: Parse workbook rels
        var workbookRels = ParseWorkbookRels(zip);

        // Step 3: Parse shared strings
        var sharedStrings = ParseSharedStrings(zip);

        // Step 4: Parse styles
        var styles = ParseStyles(zip);

        // Step 5 & 6: Process each sheet
        int pageNumber = 1;
        for (int si = 0; si < sheetNames.Count; si++)
        {
            string sheetName = sheetNames[si];
            string rId       = sheetRIds[si];

            if (!workbookRels.TryGetValue(rId, out string? target))
                continue;

            // Normalize path: target may be "worksheets/sheet1.xml", stored as "xl/worksheets/sheet1.xml"
            string zipPath = target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)
                ? target
                : "xl/" + target;

            var sheetEntry = zip.GetEntry(zipPath) ?? zip.GetEntry(zipPath.Replace('/', '\\'));
            if (sheetEntry is null) continue;

            using var sheetStream = sheetEntry.Open();
            var sheetXml = XDocument.Load(sheetStream);

            var sheetPages = LayoutSheet(
                sheetXml, sheetName, sharedStrings, styles, options, ref pageNumber);

            pages.AddRange(sheetPages);
        }

        return new ConversionResult { Pages = pages, Document = document };
    }

    // ── Step 1: Parse workbook.xml ─────────────────────────────────────────────
    private static (List<string> names, List<string> rIds) ParseWorkbook(ZipArchive zip)
    {
        var names = new List<string>();
        var rIds  = new List<string>();

        var entry = zip.GetEntry("xl/workbook.xml");
        if (entry is null) return (names, rIds);

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        var root = doc.Root;
        if (root is null) return (names, rIds);

        var sheets = root.Descendants(_ns + "sheet");
        foreach (var sheet in sheets)
        {
            string name = sheet.Attribute("name")?.Value ?? "Sheet";
            string rId  = sheet.Attribute(_r + "id")?.Value ?? string.Empty;
            if (!string.IsNullOrEmpty(rId))
            {
                names.Add(name);
                rIds.Add(rId);
            }
        }
        return (names, rIds);
    }

    // ── Step 2: Parse workbook.xml.rels ───────────────────────────────────────
    private static Dictionary<string, string> ParseWorkbookRels(ZipArchive zip)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Try both common paths
        var entry = zip.GetEntry("xl/_rels/workbook.xml.rels")
                 ?? zip.GetEntry("xl/workbook.xml.rels");
        if (entry is null) return map;

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        var root = doc.Root;
        if (root is null) return map;

        // Relationships can be under default or explicit namespace
        foreach (var rel in root.Descendants())
        {
            if (!rel.Name.LocalName.Equals("Relationship", StringComparison.OrdinalIgnoreCase))
                continue;
            string? id     = rel.Attribute("Id")?.Value;
            string? target = rel.Attribute("Target")?.Value;
            if (id is not null && target is not null)
                map[id] = target;
        }
        return map;
    }

    // ── Step 3: Parse sharedStrings.xml ──────────────────────────────────────
    private static List<string> ParseSharedStrings(ZipArchive zip)
    {
        var list  = new List<string>();
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return list;

        using var stream = entry.Open();
        var doc  = XDocument.Load(stream);
        var root = doc.Root;
        if (root is null) return list;

        foreach (var si in root.Elements(_ns + "si"))
        {
            // Collect all <t> descendants and concatenate
            var sb = new System.Text.StringBuilder();
            foreach (var t in si.Descendants(_ns + "t"))
                sb.Append(t.Value);
            list.Add(sb.ToString());
        }
        return list;
    }

    // ── Step 4: Parse styles.xml ──────────────────────────────────────────────
    private static List<XfStyle> ParseStyles(ZipArchive zip)
    {
        var result = new List<XfStyle>();
        var entry  = zip.GetEntry("xl/styles.xml");
        if (entry is null) return result;

        using var stream = entry.Open();
        var doc  = XDocument.Load(stream);
        var root = doc.Root;
        if (root is null) return result;

        // Parse custom numFmts
        var numFmtMap = new Dictionary<int, string>();
        var numFmtsEl = root.Element(_ns + "numFmts");
        if (numFmtsEl is not null)
        {
            foreach (var nf in numFmtsEl.Elements(_ns + "numFmt"))
            {
                if (int.TryParse(nf.Attribute("numFmtId")?.Value, out int nfId))
                    numFmtMap[nfId] = nf.Attribute("formatCode")?.Value ?? string.Empty;
            }
        }

        // Parse fonts
        var fontStyles = new List<(bool bold, bool italic, float sizePt, string color)>();
        var fontsEl = root.Element(_ns + "fonts");
        if (fontsEl is not null)
        {
            foreach (var font in fontsEl.Elements(_ns + "font"))
            {
                bool bold   = font.Element(_ns + "b") is not null;
                bool italic = font.Element(_ns + "i") is not null;

                float size  = SpreadsheetFontSizePt;
                var szEl    = font.Element(_ns + "sz");
                if (szEl is not null && float.TryParse(
                    szEl.Attribute("val")?.Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float parsedSz))
                    size = Math.Max(6f, parsedSz);

                string color = "000000";
                var colorEl  = font.Element(_ns + "color");
                if (colorEl is not null)
                {
                    string? rgb = colorEl.Attribute("rgb")?.Value;
                    if (rgb is not null && rgb.Length >= 6)
                        color = rgb.Length == 8 ? rgb.Substring(2) : rgb; // strip alpha if ARGB
                }

                fontStyles.Add((bold, italic, size, color));
            }
        }

        // Parse fills
        var fillBgColors = new List<string?>();
        var fillsEl = root.Element(_ns + "fills");
        if (fillsEl is not null)
        {
            foreach (var fill in fillsEl.Elements(_ns + "fill"))
            {
                string? bgColor = null;
                var patFill     = fill.Element(_ns + "patternFill");
                if (patFill is not null)
                {
                    var fgColor = patFill.Element(_ns + "fgColor");
                    if (fgColor is not null)
                    {
                        string? rgb = fgColor.Attribute("rgb")?.Value;
                        if (rgb is not null && rgb.Length >= 6)
                            bgColor = rgb.Length == 8 ? rgb.Substring(2) : rgb;
                    }
                }
                fillBgColors.Add(bgColor);
            }
        }

        // Parse cellXfs
        var cellXfsEl = root.Element(_ns + "cellXfs");
        if (cellXfsEl is not null)
        {
            foreach (var xf in cellXfsEl.Elements(_ns + "xf"))
            {
                int fontId   = ParseIntAttr(xf, "fontId");
                int fillId   = ParseIntAttr(xf, "fillId");
                int numFmtId = ParseIntAttr(xf, "numFmtId");

                var style = new XfStyle { NumFmtId = numFmtId };

                // Apply font
                if (fontId >= 0 && fontId < fontStyles.Count)
                {
                    var (bold, italic, sizePt, color) = fontStyles[fontId];
                    style.Bold      = bold;
                    style.Italic    = italic;
                    style.FontSizePt= sizePt;
                    style.ColorHex  = color;
                }

                // Apply fill
                if (fillId >= 0 && fillId < fillBgColors.Count)
                    style.BgColorHex = fillBgColors[fillId];

                // Alignment
                var alignEl = xf.Element(_ns + "alignment");
                if (alignEl is not null)
                {
                    style.Alignment = alignEl.Attribute("horizontal")?.Value ?? "general";
                    string? wrap    = alignEl.Attribute("wrapText")?.Value;
                    style.WrapText  = wrap == "1" || wrap == "true";
                }

                result.Add(style);
            }
        }

        return result;
    }

    private static int ParseIntAttr(XElement el, string attrName)
    {
        string? val = el.Attribute(attrName)?.Value;
        return int.TryParse(val, out int v) ? v : 0;
    }

    // ── Step 5 & 6: Layout one sheet ─────────────────────────────────────────
    private List<LayoutPage> LayoutSheet(
        XDocument sheetXml,
        string sheetName,
        List<string> sharedStrings,
        List<XfStyle> styles,
        ConversionOptions options,
        ref int pageNumber)
    {
        var pages   = new List<LayoutPage>();
        var root    = sheetXml.Root;
        if (root is null) return pages;

        int localPageNumber = pageNumber;

        float pageW    = options.PageWidthPt;
        float pageH    = options.PageHeightPt;
        float marginL  = options.MarginLeftPt;
        float marginR  = options.MarginRightPt;
        float marginT  = options.MarginTopPt;
        float marginB  = options.MarginBottomPt;
        float contentW = pageW - marginL - marginR;

        // ── Parse column widths ──────────────────────────────────────────────
        var colWidths = new Dictionary<int, float>(); // 1-based column index → pt
        var colsEl    = root.Element(_ns + "cols");
        if (colsEl is not null)
        {
            foreach (var col in colsEl.Elements(_ns + "col"))
            {
                int min  = ParseIntAttr(col, "min");
                int max  = ParseIntAttr(col, "max");
                string? wStr = col.Attribute("width")?.Value;
                float wPt = DefaultColWidthPt;
                if (wStr is not null && float.TryParse(
                    wStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float w))
                {
                    // Excel "character units": roughly 7pt per char at default font
                    wPt = Math.Max(14f, w * 7f);
                }
                for (int ci = min; ci <= max; ci++)
                    colWidths[ci] = wPt;
            }
        }

        // ── Parse merge cells ────────────────────────────────────────────────
        // Key: (row, col) → (rowSpan, colSpan) for the top-left cell of a merge
        var mergeOrigins = new Dictionary<(int r, int c), (int rs, int cs)>();
        var mergeCovered = new HashSet<(int r, int c)>(); // non-origin cells in merges
        var mergeCellsEl = root.Element(_ns + "mergeCells");
        if (mergeCellsEl is not null)
        {
            foreach (var mc in mergeCellsEl.Elements(_ns + "mergeCell"))
            {
                string? refStr = mc.Attribute("ref")?.Value;
                if (refStr is null) continue;
                var parts = refStr.Split(':');
                if (parts.Length != 2) continue;
                var (r1, c1) = ParseCellRef(parts[0]);
                var (r2, c2) = ParseCellRef(parts[1]);
                int rs = r2 - r1 + 1;
                int cs = c2 - c1 + 1;
                mergeOrigins[(r1, c1)] = (rs, cs);
                for (int rr = r1; rr <= r2; rr++)
                    for (int cc = c1; cc <= c2; cc++)
                        if (rr != r1 || cc != c1)
                            mergeCovered.Add((rr, cc));
            }
        }

        // ── Parse sheet data ─────────────────────────────────────────────────
        // cells[row][col] = CellData   (0-based)
        var cells        = new Dictionary<int, Dictionary<int, CellData>>();
        int maxRow       = 0;
        int maxCol       = 0;

        var sheetDataEl = root.Element(_ns + "sheetData");
        if (sheetDataEl is not null)
        {
            foreach (var row in sheetDataEl.Elements(_ns + "row"))
            {
                int rowIdx = ParseIntAttr(row, "r") - 1; // 0-based
                if (rowIdx < 0) continue;
                maxRow = Math.Max(maxRow, rowIdx);

                var rowDict = new Dictionary<int, CellData>();
                cells[rowIdx] = rowDict;

                foreach (var c in row.Elements(_ns + "c"))
                {
                    string? cellRef = c.Attribute("r")?.Value;
                    if (cellRef is null) continue;
                    var (_, colIdx) = ParseCellRef(cellRef);
                    maxCol = Math.Max(maxCol, colIdx);

                    string cellType = c.Attribute("t")?.Value ?? string.Empty;
                    int styleIdx    = ParseIntAttr(c, "s");
                    string rawValue = c.Element(_ns + "v")?.Value ?? string.Empty;

                    string displayValue;
                    bool isNumber = false;

                    switch (cellType)
                    {
                        case "s": // shared string
                            if (int.TryParse(rawValue, out int ssIdx) && ssIdx < sharedStrings.Count)
                                displayValue = sharedStrings[ssIdx];
                            else
                                displayValue = rawValue;
                            break;

                        case "b": // boolean
                            displayValue = rawValue == "1" ? "TRUE" : "FALSE";
                            break;

                        case "e": // error
                            displayValue = rawValue;
                            break;

                        case "str": // formula result string
                            displayValue = rawValue;
                            break;

                        case "inlineStr": // inline string
                        {
                            var sb = new System.Text.StringBuilder();
                            var isEl = c.Element(_ns + "is");
                            if (isEl is not null)
                                foreach (var t in isEl.Descendants(_ns + "t"))
                                    sb.Append(t.Value);
                            displayValue = sb.ToString();
                            break;
                        }

                        default: // number or empty
                            if (!string.IsNullOrEmpty(rawValue))
                            {
                                displayValue = FormatNumber(rawValue, styleIdx, styles);
                                isNumber     = true;
                            }
                            else
                                displayValue = string.Empty;
                            break;
                    }

                    var cellData = new CellData
                    {
                        Value      = displayValue,
                        IsNumber   = isNumber,
                        StyleIdx   = styleIdx,
                        IsMergeChild = mergeCovered.Contains((rowIdx, colIdx)),
                    };

                    if (mergeOrigins.TryGetValue((rowIdx, colIdx), out var span))
                    {
                        cellData.RowSpan = span.rs;
                        cellData.ColSpan = span.cs;
                    }

                    rowDict[colIdx] = cellData;
                }
            }
        }

        // ── Parse row heights ────────────────────────────────────────────────
        var rowHeights = new Dictionary<int, float>(); // 0-based row → pt
        if (sheetDataEl is not null)
        {
            foreach (var row in sheetDataEl.Elements(_ns + "row"))
            {
                int rowIdx = ParseIntAttr(row, "r") - 1;
                string? htStr = row.Attribute("ht")?.Value;
                if (htStr is not null && float.TryParse(
                    htStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float ht))
                    rowHeights[rowIdx] = Math.Max(8f, ht);
                else
                    rowHeights[rowIdx] = DefaultRowHeightPt;
            }
        }

        if (maxRow == 0 && maxCol == 0 && cells.Count == 0)
            return pages; // empty sheet

        int totalCols = maxCol + 1;
        int totalRows = maxRow + 1;

        // ── Compute column widths, capping to content width ──────────────────
        var colWidthsPt = new float[totalCols];
        for (int ci = 0; ci < totalCols; ci++)
        {
            colWidthsPt[ci] = colWidths.TryGetValue(ci + 1, out float w) ? w : DefaultColWidthPt;
        }

        float totalWidth = 0f;
        foreach (var w in colWidthsPt) totalWidth += w;

        // Scale proportionally if too wide
        if (totalWidth > contentW && totalWidth > 0f)
        {
            float scale = contentW / totalWidth;
            for (int ci = 0; ci < totalCols; ci++)
                colWidthsPt[ci] *= scale;
            totalWidth = contentW;
        }

        // ── Column header row (A, B, C…) ─────────────────────────────────────
        // We'll emit header row A/B/C above the data rows

        // ── Build pages ───────────────────────────────────────────────────────
        // Sheet header height at top
        float sheetHeaderH  = 16f;
        float colHeaderH    = HeaderRowHeightPt;

        // Starting Y after sheet header and column headers on each page
        float pageStartY(LayoutPage pg) => pg.Height - marginT - sheetHeaderH - colHeaderH - 2f;

        LayoutPage? currentPage = null;
        float curY = 0f;

        void StartNewPage()
        {
            currentPage = new LayoutPage
            {
                PageNumber = localPageNumber++,
                Width      = pageW,
                Height     = pageH,
            };
            pages.Add(currentPage);

            // Sheet name header banner
            currentPage.Boxes.Add(new LayoutBox
            {
                Kind       = LayoutBoxKind.Shading,
                ShadingX   = marginL,
                ShadingY   = pageH - marginT - sheetHeaderH,
                ShadingW   = totalWidth,
                ShadingH   = sheetHeaderH,
                BgColorHex = SheetHeaderBgHex,
            });
            float sheetHeaderTextY = pageH - marginT - sheetHeaderH
                + AfmMetrics.GetDescentPt("Helvetica", SheetHeaderFontSizePt)
                + (sheetHeaderH - AfmMetrics.GetLineHeight("Helvetica", SheetHeaderFontSizePt)) / 2f
                + AfmMetrics.GetAscentPt("Helvetica", SheetHeaderFontSizePt);
            currentPage.Boxes.Add(new LayoutBox
            {
                Kind       = LayoutBoxKind.TextRun,
                Text       = sheetName,
                FontName   = "Helvetica-Bold",
                FontSizePt = SheetHeaderFontSizePt,
                ColorHex   = SheetHeaderFgHex,
                X          = marginL + 4f,
                Y          = sheetHeaderTextY,
                Width      = totalWidth,
            });

            // Column header row (A, B, C…)
            float colHeaderY = pageH - marginT - sheetHeaderH - colHeaderH;

            // Background for column headers
            currentPage.Boxes.Add(new LayoutBox
            {
                Kind       = LayoutBoxKind.Shading,
                ShadingX   = marginL,
                ShadingY   = colHeaderY,
                ShadingW   = totalWidth,
                ShadingH   = colHeaderH,
                BgColorHex = HeaderBgColorHex,
            });

            // Individual column header labels and grid lines
            float cx = marginL;
            for (int ci = 0; ci < totalCols; ci++)
            {
                float cw = colWidthsPt[ci];
                string colLabel = ColIndexToLetter(ci);

                float labelW  = AfmMetrics.MeasureString(colLabel, "Helvetica-Bold", 7f);
                float labelX  = cx + (cw - labelW) / 2f;
                float labelY  = colHeaderY + AfmMetrics.GetAscentPt("Helvetica-Bold", 7f)
                                + (colHeaderH - AfmMetrics.GetLineHeight("Helvetica-Bold", 7f)) / 2f;

                currentPage.Boxes.Add(new LayoutBox
                {
                    Kind       = LayoutBoxKind.TextRun,
                    Text       = colLabel,
                    FontName   = "Helvetica-Bold",
                    FontSizePt = 7f,
                    ColorHex   = ChromeFgHex,
                    X          = labelX,
                    Y          = labelY,
                    Width      = cw,
                });

                // Vertical grid line between columns
                if (ci < totalCols - 1)
                {
                    currentPage.Boxes.Add(new LayoutBox
                    {
                        Kind         = LayoutBoxKind.Rule,
                        RuleX1       = cx + cw,
                        RuleY1       = colHeaderY,
                        RuleX2       = cx + cw,
                        RuleY2       = colHeaderY + colHeaderH,
                        RuleWidth    = GridLineWidthPt,
                        RuleColorHex = GridColorHex,
                    });
                }

                cx += cw;
            }

            // Thin separator below column header row (flat, no raised effect)
            currentPage.Boxes.Add(new LayoutBox
            {
                Kind         = LayoutBoxKind.Rule,
                RuleX1       = marginL,
                RuleY1       = colHeaderY,
                RuleX2       = marginL + totalWidth,
                RuleY2       = colHeaderY,
                RuleWidth    = GridLineWidthPt,
                RuleColorHex = GridColorHex,
            });

            curY = colHeaderY;
        }

        StartNewPage();

        // ── Render data rows ──────────────────────────────────────────────────
        for (int ri = 0; ri < totalRows; ri++)
        {
            float rowH = rowHeights.TryGetValue(ri, out float rh) ? rh : DefaultRowHeightPt;
            rowH = Math.Max(8f, rowH);

            // Page break check
            if (currentPage is null || curY - rowH < marginB)
            {
                StartNewPage();
            }

            float rowY = curY - rowH; // bottom of this row in PDF coords

            // Row background and cells
            cells.TryGetValue(ri, out var rowDict);

            float cx = marginL;
            for (int ci = 0; ci < totalCols; ci++)
            {
                float cw = colWidthsPt[ci];

                CellData? cell = null;
                rowDict?.TryGetValue(ci, out cell);

                // Skip cells covered by a merge
                if (cell is not null && cell.IsMergeChild)
                {
                    cx += cw;
                    continue;
                }

                XfStyle? xf = null;
                if (cell is not null && cell.StyleIdx >= 0 && cell.StyleIdx < styles.Count)
                    xf = styles[cell.StyleIdx];

                // Cell background shading
                string? bgColor = xf?.BgColorHex;
                if (IsUsableBgColor(bgColor))
                {
                    currentPage!.Boxes.Add(new LayoutBox
                    {
                        Kind       = LayoutBoxKind.Shading,
                        ShadingX   = cx,
                        ShadingY   = rowY,
                        ShadingW   = cw,
                        ShadingH   = rowH,
                        BgColorHex = bgColor!,
                    });
                }

                // Cell text
                if (cell is not null && !string.IsNullOrEmpty(cell.Value))
                {
                    bool   bold     = xf?.Bold ?? false;
                    bool   italic   = xf?.Italic ?? false;
                    float  fontSize = xf?.FontSizePt ?? SpreadsheetFontSizePt;
                    string colorHex = xf?.ColorHex ?? "000000";
                    string fontName = FontMapper.Resolve("Calibri", bold, italic);

                    // Determine horizontal alignment
                    string align = xf?.Alignment ?? "general";
                    if (align == "general")
                        align = cell.IsNumber ? "right" : "left";

                    // Truncate text to fit cell width
                    string text  = TruncateToWidth(cell.Value, fontName, fontSize, cw - CellPaddingPt * 2f);

                    float textW  = AfmMetrics.MeasureString(text, fontName, fontSize);
                    float textX;
                    switch (align)
                    {
                        case "right":
                            textX = cx + cw - textW - CellPaddingPt;
                            break;
                        case "center":
                            textX = cx + (cw - textW) / 2f;
                            break;
                        default:
                            textX = cx + CellPaddingPt;
                            break;
                    }

                    // Baseline: center text vertically in row
                    float ascentPt = AfmMetrics.GetAscentPt(fontName, fontSize);
                    float lineH    = AfmMetrics.GetLineHeight(fontName, fontSize);
                    float textY    = rowY + (rowH - lineH) / 2f + ascentPt;

                    currentPage!.Boxes.Add(new LayoutBox
                    {
                        Kind       = LayoutBoxKind.TextRun,
                        Text       = text,
                        FontName   = fontName,
                        FontSizePt = fontSize,
                        ColorHex   = colorHex,
                        X          = textX,
                        Y          = textY,
                        Width      = textW,
                    });
                }

                // Right-side vertical grid line
                currentPage!.Boxes.Add(new LayoutBox
                {
                    Kind         = LayoutBoxKind.Rule,
                    RuleX1       = cx + cw,
                    RuleY1       = rowY,
                    RuleX2       = cx + cw,
                    RuleY2       = rowY + rowH,
                    RuleWidth    = GridLineWidthPt,
                    RuleColorHex = GridColorHex,
                });

                cx += cw;
            }

            // Left border of the row
            currentPage!.Boxes.Add(new LayoutBox
            {
                Kind         = LayoutBoxKind.Rule,
                RuleX1       = marginL,
                RuleY1       = rowY,
                RuleX2       = marginL,
                RuleY2       = rowY + rowH,
                RuleWidth    = GridLineWidthPt,
                RuleColorHex = GridColorHex,
            });

            // Bottom border of the row
            currentPage!.Boxes.Add(new LayoutBox
            {
                Kind         = LayoutBoxKind.Rule,
                RuleX1       = marginL,
                RuleY1       = rowY,
                RuleX2       = marginL + totalWidth,
                RuleY2       = rowY,
                RuleWidth    = GridLineWidthPt,
                RuleColorHex = GridColorHex,
            });

            curY -= rowH;
        }

        // Top border of the very first row on the first page
        // (already handled by column-header bottom border for the header row)

        pageNumber = localPageNumber;
        return pages;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Parse "A1" → (row=0, col=0), "BC42" → (row=41, col=54).</summary>
    private static (int row, int col) ParseCellRef(string cellRef)
    {
        int i = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i])) i++;

        string colStr = cellRef.Substring(0, i);
        string rowStr = cellRef.Substring(i);

        int col = 0;
        foreach (char ch in colStr)
            col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        col--; // 0-based

        int row = int.TryParse(rowStr, out int r) ? r - 1 : 0;
        return (row, col);
    }

    /// <summary>0-based col index → column letter label (0→A, 25→Z, 26→AA).</summary>
    private static string ColIndexToLetter(int index)
    {
        index++; // 1-based
        var sb = new System.Text.StringBuilder();
        while (index > 0)
        {
            index--;
            sb.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }
        return sb.ToString();
    }

    /// <summary>Truncate text so it fits within maxWidthPt.</summary>
    private static string TruncateToWidth(string text, string fontName, float fontSize, float maxWidthPt)
    {
        if (maxWidthPt <= 0f) return string.Empty;
        float w = AfmMetrics.MeasureString(text, fontName, fontSize);
        if (w <= maxWidthPt) return text;

        // Binary-search for the longest prefix that fits with "…"
        float ellipsisW = AfmMetrics.MeasureString("…", fontName, fontSize);
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            float mw = AfmMetrics.MeasureString(text.Substring(0, mid), fontName, fontSize);
            if (mw + ellipsisW <= maxWidthPt)
                lo = mid;
            else
                hi = mid - 1;
        }
        return text.Substring(0, lo) + "…";
    }

    /// <summary>Format a numeric cell value for display, applying simple number format rules.</summary>
    private static string FormatNumber(string rawValue, int styleIdx, List<XfStyle> styles)
    {
        if (!double.TryParse(rawValue,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double num))
            return rawValue;

        int numFmtId = (styleIdx >= 0 && styleIdx < styles.Count)
            ? styles[styleIdx].NumFmtId : 0;

        // Built-in Excel number format IDs
        switch (numFmtId)
        {
            case 0:  return num.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case 1:  return ((long)num).ToString();
            case 2:  return num.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            case 9:  return (num * 100.0).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "%";
            case 10: return (num * 100.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "%";
            case 11: return num.ToString("E2", System.Globalization.CultureInfo.InvariantCulture);
            case 14: // Date: Excel serial date
                try
                {
                    var dt = DateTime.FromOADate(num);
                    return dt.ToString("M/d/yyyy");
                }
                catch { return rawValue; }
            case 15: case 16: case 17:
                try { return DateTime.FromOADate(num).ToString("d-MMM-yy"); } catch { return rawValue; }
            case 18: case 19:
                try { return DateTime.FromOADate(num).ToString("d-MMM"); } catch { return rawValue; }
            case 20: case 21:
                try { return DateTime.FromOADate(num).ToString("h:mm tt"); } catch { return rawValue; }
            case 22:
                try { return DateTime.FromOADate(num).ToString("M/d/yy h:mm tt"); } catch { return rawValue; }
            case 37: return ((long)num).ToString("N0");
            case 38: return num.ToString("N0");
            case 39: return num.ToString("N2");
            case 40: return num.ToString("N2");
            case 49: return rawValue; // Text format
            default: return num.ToString("G10", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Returns true if the color string represents a real (non-white, non-null) fill.</summary>
    private static bool IsUsableBgColor(string? hex)
    {
        if (string.IsNullOrEmpty(hex)) return false;
        // Skip white and near-white fills
        var h = hex.TrimStart('#').ToUpperInvariant();
        return h.Length == 6 && h != "FFFFFF" && h != "000000";
    }
}
