using ArtaloPDF.Fonts;
using ArtaloPDF.Model;
using ArtaloPDF.Styles;

namespace ArtaloPDF.Layout;

/// <summary>Converts the Document model into a list of LayoutPages with positioned boxes.</summary>
internal sealed class LayoutEngine
{
    private readonly StyleResolver    _styles;
    private readonly NumberingResolver _numbering;
    private readonly Document         _doc;

    public LayoutEngine(StyleResolver styles, NumberingResolver numbering, Document doc)
    {
        _styles    = styles;
        _numbering = numbering;
        _doc       = doc;
    }

    // ── Public entry point ────────────────────────────────────────────────────

    public List<LayoutPage> Layout()
    {
        var pages = new List<LayoutPage>();
        var sec   = _doc.Section;

        float pageW    = sec.PageWidthPt;
        float pageH    = sec.PageHeightPt;
        float marginT  = sec.MarginTopPt;
        float marginB  = sec.MarginBottomPt;
        float marginL  = sec.MarginLeftPt;
        float marginR  = sec.MarginRightPt;
        float contentW = pageW - marginL - marginR;
        float contentH = pageH - marginT - marginB;

        // Pre-layout header/footer
        float headerH = 0f, footerH = 0f;
        List<LayoutBox>? headerBoxes = null, footerBoxes = null;

        if (_doc.DefaultHeader?.Count > 0)
        {
            headerBoxes = new List<LayoutBox>();
            headerH = LayoutParagraphList(_doc.DefaultHeader, marginL, pageH - marginT + sec.HeaderDistPt,
                contentW, pageH, marginT, marginB, headerBoxes, forceSinglePage: true);
        }
        if (_doc.DefaultFooter?.Count > 0)
        {
            footerBoxes = new List<LayoutBox>();
            footerH = LayoutParagraphList(_doc.DefaultFooter, marginL, marginB - sec.FooterDistPt,
                contentW, pageH, marginT, marginB, footerBoxes, forceSinglePage: true);
        }

        // Adjust content area for header/footer
        float contentTop = pageH - marginT;   // PDF Y coord of top content line

        // State
        var currentPage = NewPage(pages, pageW, pageH);
        float curY      = contentTop;  // current Y cursor (descending; PDF is Y-up so this = distance from top)

        bool isFirstPage = true;

        foreach (var element in _doc.Body)
        {
            if (curY < marginB + footerH + 2f)
            {
                StampHeaderFooter(currentPage, headerBoxes, footerBoxes, pageH, marginB, footerH);
                currentPage = NewPage(pages, pageW, pageH);
                curY = contentTop;
                isFirstPage = false;
            }

            float consumed = LayoutBodyElement(element, marginL, curY, contentW,
                pageH, marginT, marginB, footerH, currentPage, pages, ref curY,
                contentTop, pageW);
        }

        StampHeaderFooter(currentPage, headerBoxes, footerBoxes, pageH, marginB, footerH);

        // Stamp page numbers (post-process: replace PAGE/NUMPAGES placeholders)
        int totalPages = pages.Count;
        foreach (var page in pages)
        {
            foreach (var box in page.Boxes)
            {
                if (box.Kind == LayoutBoxKind.TextRun)
                {
                    if (box.Text == "\x01PAGE\x01")
                        box.Text = page.PageNumber.ToString();
                    else if (box.Text == "\x01NUMPAGES\x01")
                        box.Text = totalPages.ToString();
                }
            }
        }

        return pages;
    }

    // ── Internal layout: used by TableLayout too ─────────────────────────────

    internal float LayoutBodyElements(IEnumerable<IBodyElement> elements,
        float startX, float startY, float availW,
        float pageH, float marginT, float marginB,
        List<LayoutBox> boxes, bool forceSinglePage)
    {
        float curY = startY;
        foreach (var el in elements)
        {
            float h = LayoutBodyElementSimple(el, startX, curY, availW, pageH, marginT, marginB, boxes, forceSinglePage);
            curY -= h;
        }
        return startY - curY;
    }

    private float LayoutBodyElementSimple(IBodyElement element,
        float x, float y, float availW,
        float pageH, float marginT, float marginB,
        List<LayoutBox> boxes, bool forceSinglePage)
    {
        if (element is Paragraph para)
            return LayoutParagraphSimple(para, x, y, availW, pageH, marginT, marginB, boxes);
        if (element is Table tbl)
        {
            var tl = new TableLayout(_styles, _numbering, _doc);
            return tl.Layout(tbl, x, y, availW, pageH, marginT, marginB, boxes);
        }
        return 0f;
    }

    private float LayoutBodyElement(IBodyElement element, float marginL, float curY,
        float contentW, float pageH, float marginT, float marginB, float footerH,
        LayoutPage currentPage, List<LayoutPage> pages, ref float yCursor,
        float contentTop, float pageW)
    {
        if (element is Paragraph para)
        {
            // Check for explicit page break
            var pp = _styles.ResolveParagraphProperties(para);
            if (pp.PageBreakBefore || para.IsPageBreak)
            {
                StampHeaderFooter(currentPage, null, null, pageH, marginB, footerH);
                var np = NewPage(pages, pageW, pageH);
                pages[^1] = np;  // already added by NewPage
                yCursor   = contentTop;
                currentPage = np;
                if (para.IsPageBreak) return 0f;
            }

            var paraBoxes  = new List<LayoutBox>();
            float paraH    = LayoutParagraphSimple(para, marginL, yCursor, contentW,
                pageH, marginT, marginB, paraBoxes);

            // Check if paragraph fits on current page
            if (yCursor - paraH < marginB + footerH + 2f && yCursor < contentTop)
            {
                StampHeaderFooter(currentPage, null, null, pageH, marginB, footerH);
                currentPage = NewPage(pages, pageW, pageH);
                yCursor     = contentTop;
                paraBoxes.Clear();
                paraH = LayoutParagraphSimple(para, marginL, yCursor, contentW,
                    pageH, marginT, marginB, paraBoxes);
            }

            currentPage.Boxes.AddRange(paraBoxes);
            yCursor -= paraH;
            return paraH;
        }

        if (element is Table tbl)
        {
            var tl       = new TableLayout(_styles, _numbering, _doc);
            var tblBoxes = new List<LayoutBox>();
            float tblH   = tl.Layout(tbl, marginL, yCursor, contentW,
                pageH, marginT, marginB, tblBoxes);

            // If table doesn't fit and we're not at top, move to new page
            if (yCursor - tblH < marginB + footerH + 2f && yCursor < contentTop)
            {
                StampHeaderFooter(currentPage, null, null, pageH, marginB, footerH);
                currentPage = NewPage(pages, pageW, pageH);
                yCursor     = contentTop;
                tblBoxes.Clear();
                tblH = tl.Layout(tbl, marginL, yCursor, contentW,
                    pageH, marginT, marginB, tblBoxes);
            }

            currentPage.Boxes.AddRange(tblBoxes);
            yCursor -= tblH;
            return tblH;
        }

        return 0f;
    }

    private float LayoutParagraphList(List<Paragraph> paragraphs,
        float x, float y, float availW,
        float pageH, float marginT, float marginB,
        List<LayoutBox> boxes, bool forceSinglePage)
    {
        float total = 0f;
        foreach (var para in paragraphs)
        {
            float h = LayoutParagraphSimple(para, x, y - total, availW, pageH, marginT, marginB, boxes);
            total += h;
        }
        return total;
    }

    // ── Paragraph layout ──────────────────────────────────────────────────────

    private float LayoutParagraphSimple(Paragraph para, float x, float startY,
        float availW, float pageH, float marginT, float marginB, List<LayoutBox> boxes)
    {
        var pp     = _styles.ResolveParagraphProperties(para);
        float spBefore = pp.SpaceBeforePt ?? 0f;
        float spAfter  = pp.SpaceAfterPt  ?? 0f;
        float indL = pp.IndentLeftPt  ?? 0f;
        float indR = pp.IndentRightPt ?? 0f;
        float first= pp.IndentFirstLinePt ?? 0f;
        float lineW= availW - indL - indR;
        float curX = x + indL;

        // List item handling
        string? listLabel = null;
        RunProperties? listLabelRunProps = null;
        float listLabelWidth = 0f;
        float listHangingPt  = 0f;

        if (pp.NumId.HasValue && pp.NumId.Value != 0)
        {
            var level = _styles.ResolveNumberingLevel(pp);
            if (level is not null)
            {
                listLabel = _numbering.GetLabel(pp.NumId.Value, pp.Ilvl ?? 0);
                listLabelRunProps = level.RunProps;

                // Override indents from list level
                if (level.IndentLeftPt > 0) { indL = level.IndentLeftPt; curX = x + indL; lineW = availW - indL - indR; }
                if (level.IndentHangingPt != 0)
                {
                    listHangingPt = Math.Abs(level.IndentHangingPt);
                    if (level.IndentHangingPt > 0) first = -listHangingPt;
                }

                var labelFontName = FontMapper.Resolve(
                    listLabelRunProps?.FontFamily ?? listLabelRunProps?.FontFamilyAscii,
                    listLabelRunProps?.Bold == true,
                    listLabelRunProps?.Italic == true);
                var labelSize = listLabelRunProps?.FontSizePt ?? 12f;
                listLabelWidth = AfmMetrics.MeasureString(listLabel + " ", labelFontName, labelSize);
            }
        }

        // Build fragments from runs
        var runInfos = BuildRunInfos(para, pp);
        float effectiveLineW = lineW - (first < 0 ? -first : 0); // first line width for hanging
        var fragments = LineBreaker.RunsToFragments(runInfos, 36f /* default tab = 0.5in */);
        var lines     = LineBreaker.BreakIntoLines(fragments, lineW);

        if (lines.Count == 0)
        {
            // Empty paragraph — still takes up line height
            float emptyH = GetDefaultLineHeight(para, pp);
            return spBefore + emptyH + spAfter;
        }

        // Line spacing
        float lineSpacingRatio = 1.0f;
        float lineSpacingExact = 0f;
        if (pp.LineSpacingPt.HasValue)
        {
            if (pp.LineSpacingRule == LineSpacingRule.Auto)
                lineSpacingRatio = pp.LineSpacingPt.Value;
            else
                lineSpacingExact = pp.LineSpacingPt.Value;
        }

        float totalH = spBefore;
        float curY   = startY - spBefore;
        bool isFirst  = true;

        foreach (var line in lines)
        {
            if (line.IsPageBreak) continue; // handled at higher level

            float lineH;
            if (lineSpacingExact > 0f)
                lineH = lineSpacingExact;
            else
            {
                lineH = (line.LineHeight > 0 ? line.LineHeight : 14f) * lineSpacingRatio;
                lineH = Math.Max(lineH, line.MaxAscent + line.MaxDescent);
            }

            float lineX   = curX + (isFirst ? Math.Max(0, first) : 0f);
            float lineAvW = lineW - (isFirst ? Math.Max(0, first) : 0f);

            // For hanging indent: label goes at normal curX, content is indented
            if (isFirst && listLabel is not null)
            {
                var labelFontName  = FontMapper.Resolve(
                    listLabelRunProps?.FontFamily ?? listLabelRunProps?.FontFamilyAscii,
                    listLabelRunProps?.Bold == true,
                    listLabelRunProps?.Italic == true);
                var labelSize  = listLabelRunProps?.FontSizePt ?? 12f;
                var labelColor = listLabelRunProps?.ColorHex ?? "000000";

                boxes.Add(new LayoutBox
                {
                    Kind       = LayoutBoxKind.TextRun,
                    Text       = listLabel,
                    FontName   = labelFontName,
                    FontSizePt = labelSize,
                    ColorHex   = labelColor,
                    X          = curX + first, // for hanging indent, first is negative
                    Y          = curY - line.MaxAscent,
                    Width      = listLabelWidth
                });
            }

            // Alignment
            float lineContentWidth = line.TotalWidth;
            float xOffset = 0f;
            switch (pp.Alignment)
            {
                case TextAlignment.Center:
                    xOffset = (lineAvW - lineContentWidth) / 2f;
                    break;
                case TextAlignment.Right:
                    xOffset = lineAvW - lineContentWidth;
                    break;
                case TextAlignment.Justify when !line.IsForcedLineBreak && line != lines[^1]:
                    // Justified: spaces get extra width
                    int spaces = line.Fragments.Count(f => f.IsSpace);
                    float extra = spaces > 0 ? (lineAvW - lineContentWidth) / spaces : 0f;
                    xOffset = 0f;
                    float jx = lineX + xOffset;
                    foreach (var frag in line.Fragments)
                    {
                        EmitFragment(frag, jx, curY - line.MaxAscent, lineH, boxes);
                        jx += frag.Width + (frag.IsSpace ? extra : 0f);
                    }
                    goto nextLine;
            }

            {
                float fx = lineX + xOffset;
                foreach (var frag in line.Fragments)
                {
                    EmitFragment(frag, fx, curY - line.MaxAscent, lineH, boxes);
                    fx += frag.Width;
                }
            }

            nextLine:
            curY   -= lineH;
            totalH += lineH;
            isFirst = false;
        }

        totalH += spAfter;
        return totalH;
    }

    private static void EmitFragment(LineBreaker.Fragment frag, float x, float baselineY,
        float lineHeight, List<LayoutBox> boxes)
    {
        if (frag.IsImage)
        {
            boxes.Add(new LayoutBox
            {
                Kind      = LayoutBoxKind.Image,
                ImageRelId= frag.ImageRelId,
                ImgX      = x,
                ImgY      = baselineY,
                ImgW      = frag.ImageWidthPt,
                ImgH      = frag.ImageHeightPt
            });
            return;
        }

        if (string.IsNullOrEmpty(frag.Text) || frag.Text.All(c => c == ' ') && !frag.Underline)
            return;

        // Background highlight
        if (frag.BgColorHex is not null && frag.BgColorHex != "FFFFFF" && frag.BgColorHex != "auto")
        {
            float ascent = AfmMetrics.GetAscentPt(frag.FontName, frag.FontSizePt);
            float descent= -AfmMetrics.GetDescentPt(frag.FontName, frag.FontSizePt);
            boxes.Add(new LayoutBox
            {
                Kind      = LayoutBoxKind.Shading,
                ShadingX  = x,
                ShadingY  = baselineY - descent,
                ShadingW  = frag.Width,
                ShadingH  = ascent + descent,
                BgColorHex= frag.BgColorHex
            });
        }

        boxes.Add(new LayoutBox
        {
            Kind        = LayoutBoxKind.TextRun,
            Text        = frag.Text,
            FontName    = frag.FontName,
            FontSizePt  = frag.FontSizePt,
            ColorHex    = frag.ColorHex,
            X           = x,
            Y           = baselineY,
            Width       = frag.Width,
            Underline   = frag.Underline,
            Strikethrough= frag.Strikethrough,
            CharSpacingPt= frag.CharSpacingPt
        });

        // Underline rule (below baseline = lower Y in PDF coord space)
        if (frag.Underline)
        {
            float uy = baselineY + AfmMetrics.GetDescentPt(frag.FontName, frag.FontSizePt) * 0.3f;
            boxes.Add(new LayoutBox
            {
                Kind      = LayoutBoxKind.Rule,
                RuleX1    = x,
                RuleY1    = uy,
                RuleX2    = x + frag.Width,
                RuleY2    = uy,
                RuleWidth = frag.FontSizePt / 20f,
                RuleColorHex = frag.ColorHex
            });
        }

        // Strikethrough rule (above baseline = ~1/3 cap height, higher Y in PDF space)
        if (frag.Strikethrough)
        {
            float sy = baselineY + AfmMetrics.GetAscentPt(frag.FontName, frag.FontSizePt) * 0.35f;
            boxes.Add(new LayoutBox
            {
                Kind      = LayoutBoxKind.Rule,
                RuleX1    = x,
                RuleY1    = sy,
                RuleX2    = x + frag.Width,
                RuleY2    = sy,
                RuleWidth = frag.FontSizePt / 20f,
                RuleColorHex = frag.ColorHex
            });
        }
    }

    // ── Build run info tuples for LineBreaker ─────────────────────────────────

    private IEnumerable<(string text, string fontName, float size, string colorHex,
                         string? bgColor, bool underline, bool strike, float spacing,
                         bool isTab, bool isLineBreak, bool isPageBreak,
                         bool isImage, string? imageRelId, float imageW, float imageH)>
        BuildRunInfos(Paragraph para, ParagraphProperties pp)
    {
        foreach (var run in para.Runs)
        {
            if (run.Kind == InlineKind.Break)
            {
                yield return ("", "Helvetica", 12f, "000000", null, false, false, 0f,
                    false,
                    run.BreakKind == BreakKind.Line,
                    run.BreakKind == BreakKind.Page,
                    false, null, 0f, 0f);
                continue;
            }

            if (run.Kind == InlineKind.Tab)
            {
                yield return ("", "Helvetica", 12f, "000000", null, false, false, 0f,
                    true, false, false, false, null, 0f, 0f);
                continue;
            }

            if (run.Kind == InlineKind.Image)
            {
                float w = run.WidthEmu  / 914400f * 72f;  // EMU → inches → points
                float h = run.HeightEmu / 914400f * 72f;
                yield return ("", "Helvetica", 12f, "000000", null, false, false, 0f,
                    false, false, false, true, run.ImageRelId, w, h);
                continue;
            }

            if (run.Kind == InlineKind.Field)
            {
                // Emit field result as text
                var fieldText = run.FieldType switch
                {
                    "PAGE"     => "\x01PAGE\x01",     // placeholder replaced after layout
                    "NUMPAGES" => "\x01NUMPAGES\x01",
                    _          => run.FieldResult ?? ""
                };
                if (string.IsNullOrEmpty(fieldText)) continue;
                var rp = _styles.ResolveRunProperties(run, para);
                var fn = FontMapper.Resolve(rp.FontFamily ?? rp.FontFamilyAscii,
                    rp.Bold == true, rp.Italic == true);
                var sz = rp.FontSizePt ?? 12f;
                yield return (fieldText, fn, sz, rp.ColorHex ?? "000000",
                    rp.HighlightColor != null ? HighlightToHex(rp.HighlightColor) : rp.ShadingFillHex,
                    rp.Underline == UnderlineStyle.Single, rp.Strikethrough == true, rp.CharSpacingPt ?? 0f,
                    false, false, false, false, null, 0f, 0f);
                continue;
            }

            if (run.Kind == InlineKind.Text && !string.IsNullOrEmpty(run.Text))
            {
                var rp    = _styles.ResolveRunProperties(run, para);
                bool bold = rp.Bold == true;
                bool ital = rp.Italic == true;
                var fn    = FontMapper.Resolve(rp.FontFamily ?? rp.FontFamilyAscii, bold, ital);
                var sz    = rp.FontSizePt ?? 12f;
                var color = rp.ColorHex ?? "000000";
                if (color == "auto") color = "000000";

                string text = run.Text;
                if (rp.Caps == true)    text = text.ToUpperInvariant();
                if (rp.SmallCaps == true) text = text.ToUpperInvariant(); // simplified: no size change

                string? bgColor = rp.HighlightColor != null ? HighlightToHex(rp.HighlightColor) : rp.ShadingFillHex;

                yield return (text, fn, sz, color, bgColor,
                    rp.Underline == UnderlineStyle.Single || rp.Underline == UnderlineStyle.Double,
                    rp.Strikethrough == true,
                    rp.CharSpacingPt ?? 0f,
                    false, false, false, false, null, 0f, 0f);
            }
        }
    }

    private static string? HighlightToHex(string? name) => name switch
    {
        "yellow"      => "FFFF00",
        "green"       => "00FF00",
        "cyan"        => "00FFFF",
        "magenta"     or "pink" => "FF00FF",
        "red"         => "FF0000",
        "blue"        => "0000FF",
        "darkBlue"    => "00008B",
        "darkCyan"    => "008B8B",
        "darkGreen"   => "006400",
        "darkMagenta" => "8B008B",
        "darkRed"     => "8B0000",
        "darkYellow"  => "808000",
        "darkGray"    => "A9A9A9",
        "lightGray"   => "D3D3D3",
        "white"       => "FFFFFF",
        "black"       => "000000",
        _             => null
    };

    private float GetDefaultLineHeight(Paragraph para, ParagraphProperties pp)
    {
        // Use document default font size
        float sz = _doc.DefaultRunProps?.FontSizePt ?? 12f;
        string fn = FontMapper.Resolve(_doc.DefaultRunProps?.FontFamily, false, false);
        float lh = AfmMetrics.GetLineHeight(fn, sz);
        if (pp.LineSpacingPt.HasValue && pp.LineSpacingRule == LineSpacingRule.Auto)
            lh *= pp.LineSpacingPt.Value;
        return lh;
    }

    // ── Page management ───────────────────────────────────────────────────────

    private static LayoutPage NewPage(List<LayoutPage> pages, float pageW, float pageH)
    {
        var page = new LayoutPage
        {
            PageNumber = pages.Count + 1,
            Width  = pageW,
            Height = pageH
        };
        pages.Add(page);
        return page;
    }

    private static void StampHeaderFooter(LayoutPage page,
        List<LayoutBox>? headerBoxes, List<LayoutBox>? footerBoxes,
        float pageH, float marginB, float footerH)
    {
        if (headerBoxes is not null) page.Boxes.AddRange(headerBoxes);
        if (footerBoxes is not null) page.Boxes.AddRange(footerBoxes);
    }
}
