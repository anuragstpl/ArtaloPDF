using System.IO.Compression;
using System.Xml.Linq;
using ArtaloPDF.Fonts;
using ArtaloPDF.Images;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;

namespace ArtaloPDF.Converters;

/// <summary>Converts .pptx (PowerPoint Open XML) to PDF. Each slide becomes one page.</summary>
public sealed class PptxConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".pptx" };

    // DrawingML namespaces
    private static readonly XNamespace P  = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A  = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R  = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace RELS = "http://schemas.openxmlformats.org/package/2006/relationships";

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        using var zip = new ZipArchive(File.OpenRead(inputPath), ZipArchiveMode.Read);

        // ── Parse ppt/presentation.xml ────────────────────────────────────────
        var presXml = GetXml(zip, "ppt/presentation.xml");
        if (presXml is null) throw new InvalidDataException("ppt/presentation.xml not found");

        // Slide size in EMU
        var slSz = presXml.Descendants(P + "sldSz").FirstOrDefault();
        long sldCx = ParseLong(slSz?.Attribute("cx")?.Value) ?? 9144000L;
        long sldCy = ParseLong(slSz?.Attribute("cy")?.Value) ?? 5143500L;
        float pageW = EmuToPt(sldCx);
        float pageH = EmuToPt(sldCy);

        // Slide rId list (in order)
        var slideRIds = presXml.Descendants(P + "sldIdLst")
                               .FirstOrDefault()
                               ?.Elements(P + "sldId")
                               .Select(e => e.Attribute(R + "id")?.Value)
                               .Where(id => id is not null)
                               .ToList() ?? new List<string?>();

        // ── Parse ppt/_rels/presentation.xml.rels ────────────────────────────
        var presRels = ParseRels(zip, "ppt/_rels/presentation.xml.rels");

        var doc   = new Document();
        var pages = new List<LayoutPage>();

        int pageNum = 1;
        foreach (var rId in slideRIds)
        {
            if (rId is null) continue;
            if (!presRels.TryGetValue(rId, out var slideTarget)) continue;

            // Normalize path
            string slidePath = slideTarget.StartsWith("/ppt/") ? slideTarget[1..] : "ppt/" + slideTarget.TrimStart('/');
            if (slidePath.StartsWith("ppt/ppt/")) slidePath = slidePath[4..];

            var slideXml = GetXml(zip, slidePath);
            if (slideXml is null) continue;

            // Parse slide rels for images
            string slideRelsPath = GetRelsPath(slidePath);
            var slideRels = ParseRels(zip, slideRelsPath);

            // Load slide images
            foreach (var kv in slideRels)
            {
                var relType = GetRelType(zip, slideRelsPath, kv.Key);
                if (relType is null || !relType.Contains("image", StringComparison.OrdinalIgnoreCase)) continue;

                string imgPath = "ppt/" + kv.Value.TrimStart('/');
                if (kv.Value.StartsWith("../")) imgPath = "ppt/slides/../" + kv.Value[3..];
                imgPath = NormalizePath(imgPath);

                var imgData = ReadBytes(zip, imgPath);
                if (imgData is null) continue;
                var imgFileName = Path.GetFileName(imgPath);
                doc.MediaById[imgFileName] = imgData;
                doc.MediaByRelId[kv.Key]   = imgFileName;
            }

            // Layout slide
            var page = LayoutSlide(slideXml, pageNum++, pageW, pageH, slideRels);
            pages.Add(page);
        }

        if (pages.Count == 0)
        {
            // No slides parsed — create a blank page
            pages.Add(new LayoutPage { PageNumber = 1, Width = pageW, Height = pageH });
        }

        return new ConversionResult { Pages = pages, Document = doc };
    }

    // ── Slide layout ──────────────────────────────────────────────────────────

    private static LayoutPage LayoutSlide(XDocument slideXml, int pageNum, float pageW, float pageH,
        Dictionary<string, string> slideRels)
    {
        var page = new LayoutPage { PageNumber = pageNum, Width = pageW, Height = pageH };

        // Slide background
        var bgEl = slideXml.Descendants(P + "bg").FirstOrDefault();
        if (bgEl is not null)
        {
            var bgColor = ExtractSolidColor(bgEl);
            if (bgColor is not null && bgColor != "FFFFFF")
            {
                page.Boxes.Add(new LayoutBox
                {
                    Kind = LayoutBoxKind.Shading,
                    ShadingX = 0, ShadingY = 0,
                    ShadingW = pageW, ShadingH = pageH,
                    BgColorHex = bgColor
                });
            }
        }

        // Shape tree
        var spTree = slideXml.Descendants(P + "spTree").FirstOrDefault();
        if (spTree is null) return page;

        foreach (var child in spTree.Elements())
        {
            var local = child.Name.LocalName;
            switch (local)
            {
                case "sp":
                    LayoutShape(child, page, pageH, slideRels);
                    break;
                case "pic":
                    LayoutPicture(child, page, pageH, slideRels);
                    break;
                case "graphicFrame":
                    LayoutGraphicFrame(child, page, pageH, slideRels);
                    break;
                case "grpSp":
                    // Group shape — recurse
                    foreach (var gs in child.Elements())
                        if (gs.Name.LocalName is "sp" or "pic")
                        {
                            if (gs.Name.LocalName == "sp") LayoutShape(gs, page, pageH, slideRels);
                            else LayoutPicture(gs, page, pageH, slideRels);
                        }
                    break;
            }
        }

        return page;
    }

    private static void LayoutShape(XElement sp, LayoutPage page, float pageH,
        Dictionary<string, string> slideRels)
    {
        var txBody = sp.Element(P + "txBody");
        if (txBody is null) return;

        var (x, y, w, h) = GetTransform(sp, pageH);

        // Background fill
        var solidFill = sp.Descendants(A + "solidFill").FirstOrDefault();
        if (solidFill is not null)
        {
            var bgColor = GetColor(solidFill);
            if (bgColor is not null && bgColor != "FFFFFF")
            {
                page.Boxes.Add(new LayoutBox
                {
                    Kind = LayoutBoxKind.Shading,
                    ShadingX = x, ShadingY = y,
                    ShadingW = w, ShadingH = h,
                    BgColorHex = bgColor
                });
            }
        }

        // Placeholder type determines default font size
        var phType = sp.Descendants(P + "ph").FirstOrDefault()?.Attribute("type")?.Value ?? "";
        float defaultSize = phType is "title" or "ctrTitle" ? 28f : 18f;

        float curY = y + h;  // PDF Y: start at top of shape (high Y), descend
        float leftX = x + 5f; // small left padding
        float textW = Math.Max(1f, w - 10f);

        foreach (var para in txBody.Elements(A + "p"))
        {
            var (paraBoxes, paraHeight) = LayoutTextParagraph(para, leftX, curY, textW, pageH, defaultSize);
            page.Boxes.AddRange(paraBoxes);
            curY -= paraHeight;
            if (curY < y) break; // clip to shape
        }
    }

    private static void LayoutPicture(XElement pic, LayoutPage page, float pageH,
        Dictionary<string, string> slideRels)
    {
        var blip  = pic.Descendants(A + "blip").FirstOrDefault();
        string? rId = blip?.Attribute(R + "embed")?.Value;
        if (rId is null) return;
        if (!slideRels.TryGetValue(rId, out var relTarget)) return;

        var (x, y, w, h) = GetTransform(pic, pageH);

        page.Boxes.Add(new LayoutBox
        {
            Kind       = LayoutBoxKind.Image,
            ImageRelId = rId,
            ImgX = x, ImgY = y,
            ImgW = w, ImgH = h
        });
    }

    private static void LayoutGraphicFrame(XElement gf, LayoutPage page, float pageH,
        Dictionary<string, string> slideRels)
    {
        // Tables embedded in graphic frames
        var tbl = gf.Descendants(A + "tbl").FirstOrDefault();
        if (tbl is null) return;

        var (x, y, w, h) = GetTransform(gf, pageH);
        var rows = tbl.Elements(A + "tr").ToList();
        if (rows.Count == 0) return;

        int maxCols = rows.Max(r => r.Elements(A + "tc").Count());
        if (maxCols == 0) return;

        float colW  = w / maxCols;
        float rowH  = 16f; // default row height
        float curY  = y + h;

        foreach (var row in rows)
        {
            curY -= rowH;
            int colIdx = 0;
            foreach (var tc in row.Elements(A + "tc"))
            {
                float cellX = x + colIdx * colW;
                // Draw cell border
                page.Boxes.Add(new LayoutBox
                {
                    Kind = LayoutBoxKind.Rule,
                    RuleX1 = cellX, RuleY1 = curY,
                    RuleX2 = cellX + colW, RuleY2 = curY,
                    RuleWidth = 0.5f, RuleColorHex = "CCCCCC"
                });

                // Cell text
                var txBody = tc.Element(A + "txBody");
                if (txBody is not null)
                {
                    float cellTextY = curY + rowH - 2f;
                    foreach (var para in txBody.Elements(A + "p"))
                    {
                        var (boxes, ph) = LayoutTextParagraph(para, cellX + 2f, cellTextY, colW - 4f, 0, 8f);
                        page.Boxes.AddRange(boxes);
                        cellTextY -= ph;
                    }
                }
                colIdx++;
            }
        }
    }

    private static (List<LayoutBox> boxes, float height) LayoutTextParagraph(
        XElement para, float x, float topY, float maxW, float pageH, float defaultSize)
    {
        var boxes    = new List<LayoutBox>();
        var pPr      = para.Element(A + "pPr");
        string? algn = pPr?.Attribute("algn")?.Value;

        // Collect all runs into one line-breakable string set
        var fragments = new List<(string text, string font, float size, string color, bool bold, bool italic)>();

        foreach (var child in para.Elements())
        {
            var local = child.Name.LocalName;
            if (local == "r")
            {
                var rPr   = child.Element(A + "rPr");
                var text  = child.Element(A + "t")?.Value ?? "";
                bool bold = rPr?.Attribute("b")?.Value == "1";
                bool ital = rPr?.Attribute("i")?.Value == "1";
                float sz  = defaultSize;
                var szAttr = rPr?.Attribute("sz")?.Value;
                if (szAttr is not null && int.TryParse(szAttr, out int szHundredths))
                    sz = szHundredths / 100f;

                string colorHex = "000000";
                var solidFill = rPr?.Element(A + "solidFill");
                if (solidFill is not null) colorHex = GetColor(solidFill) ?? "000000";
                if (colorHex == "auto") colorHex = "000000";

                string fontName = FontMapper.Resolve(null, bold, ital);
                fragments.Add((text, fontName, sz, colorHex, bold, ital));
            }
            else if (local == "br")
            {
                fragments.Add(("\n", "Helvetica", defaultSize, "000000", false, false));
            }
            else if (local == "fld")
            {
                var text = child.Element(A + "t")?.Value ?? "";
                fragments.Add((text, "Helvetica", defaultSize, "000000", false, false));
            }
        }

        if (fragments.Count == 0)
        {
            // Empty paragraph — just return line height
            float emptyH = AfmMetrics.GetLineHeight("Helvetica", defaultSize) * 1.2f;
            return (boxes, emptyH);
        }

        // Word-wrap all fragments
        float curY = topY;
        float totalH = 0f;

        // Flatten fragments into word tokens for wrapping
        var lines = WrapFragments(fragments, maxW);
        foreach (var line in lines)
        {
            float lineH = line.Max(f => AfmMetrics.GetLineHeight(f.font, f.size)) * 1.15f;
            float lineW = line.Sum(f => AfmMetrics.MeasureString(f.text, f.font, f.size));
            float startX = algn switch
            {
                "ctr"  => x + (maxW - lineW) / 2f,
                "r"    => x + maxW - lineW,
                _      => x
            };

            float fx = startX;
            foreach (var (text, font, size, color, _, _) in line)
            {
                float tw = AfmMetrics.MeasureString(text, font, size);
                if (tw <= 0 || string.IsNullOrWhiteSpace(text)) { fx += tw; continue; }
                float baseline = curY - AfmMetrics.GetAscentPt(font, size);
                boxes.Add(new LayoutBox
                {
                    Kind = LayoutBoxKind.TextRun,
                    Text = text, FontName = font, FontSizePt = size, ColorHex = color,
                    X = fx, Y = baseline, Width = tw
                });
                fx += tw;
            }
            curY -= lineH;
            totalH += lineH;
        }

        totalH += 2f; // spacing after
        return (boxes, totalH);
    }

    private static List<List<(string text, string font, float size, string color, bool bold, bool italic)>>
        WrapFragments(
            List<(string text, string font, float size, string color, bool bold, bool italic)> frags,
            float maxW)
    {
        var lines   = new List<List<(string,string,float,string,bool,bool)>>();
        var curLine = new List<(string,string,float,string,bool,bool)>();
        float curW  = 0f;

        foreach (var (text, font, size, color, bold, ital) in frags)
        {
            if (text == "\n")
            {
                lines.Add(curLine); curLine = new(); curW = 0f;
                continue;
            }
            // Split by spaces
            var words = text.Split(' ');
            for (int wi = 0; wi < words.Length; wi++)
            {
                string word   = words[wi] + (wi < words.Length - 1 ? " " : "");
                float  wordW  = AfmMetrics.MeasureString(word, font, size);
                if (curW + wordW > maxW && curLine.Count > 0)
                {
                    lines.Add(curLine); curLine = new(); curW = 0f;
                }
                curLine.Add((word, font, size, color, bold, ital));
                curW += wordW;
            }
        }
        if (curLine.Count > 0) lines.Add(curLine);
        return lines;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static (float x, float y, float w, float h) GetTransform(XElement el, float pageH)
    {
        var xfrm = el.Descendants(A + "xfrm").FirstOrDefault();
        var off  = xfrm?.Element(A + "off");
        var ext  = xfrm?.Element(A + "ext");

        long emuX = ParseLong(off?.Attribute("x")?.Value) ?? 0L;
        long emuY = ParseLong(off?.Attribute("y")?.Value) ?? 0L;
        long emuW = ParseLong(ext?.Attribute("cx")?.Value) ?? 914400L;
        long emuH = ParseLong(ext?.Attribute("cy")?.Value) ?? 914400L;

        float ptX = EmuToPt(emuX);
        float ptW = EmuToPt(emuW);
        float ptH = EmuToPt(emuH);
        // Flip Y: PDF Y-up, EMU counts from top
        float ptY = pageH - EmuToPt(emuY) - ptH;

        return (ptX, ptY, ptW, ptH);
    }

    private static string? ExtractSolidColor(XElement el)
    {
        var solidFill = el.Descendants(A + "solidFill").FirstOrDefault();
        return solidFill is null ? null : GetColor(solidFill);
    }

    private static string? GetColor(XElement solidFill)
    {
        var srgb = solidFill.Element(A + "srgbClr");
        if (srgb is not null) return srgb.Attribute("val")?.Value;
        // Theme colors
        var schemeClr = solidFill.Element(A + "schemeClr");
        if (schemeClr is not null)
        {
            return schemeClr.Attribute("val")?.Value switch
            {
                "dk1" or "tx1" => "1E293B",   // near-black slate
                "lt1" or "bg1" => "FFFFFF",
                "dk2" or "tx2" => "475569",   // muted slate
                "lt2" or "bg2" => "F1F5F9",   // light background
                "accent1"      => "5B8DB8",   // soft steel blue
                "accent2"      => "7A9E7E",   // muted sage green
                "accent3"      => "8EB5A0",   // soft teal
                "accent4"      => "A89060",   // warm sand
                "accent5"      => "6B8CAE",   // dusty blue
                "accent6"      => "7B9E87",   // soft green
                _              => null
            };
        }
        return null;
    }

    private static Dictionary<string, string> ParseRels(ZipArchive zip, string relsPath)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var xdoc = GetXml(zip, relsPath);
        if (xdoc is null) return dict;

        foreach (var rel in xdoc.Descendants(RELS + "Relationship")
                            .Concat(xdoc.Descendants("Relationship")))
        {
            var id     = rel.Attribute("Id")?.Value;
            var target = rel.Attribute("Target")?.Value;
            if (id is not null && target is not null)
                dict[id] = target;
        }
        return dict;
    }

    private static string? GetRelType(ZipArchive zip, string relsPath, string rId)
    {
        var xdoc = GetXml(zip, relsPath);
        if (xdoc is null) return null;
        foreach (var rel in xdoc.Descendants(RELS + "Relationship")
                            .Concat(xdoc.Descendants("Relationship")))
        {
            if (rel.Attribute("Id")?.Value == rId)
                return rel.Attribute("Type")?.Value;
        }
        return null;
    }

    private static string GetRelsPath(string partPath)
    {
        var dir  = Path.GetDirectoryName(partPath)?.Replace('\\', '/') ?? "";
        var file = Path.GetFileName(partPath);
        return string.IsNullOrEmpty(dir) ? $"_rels/{file}.rels" : $"{dir}/_rels/{file}.rels";
    }

    private static string NormalizePath(string path)
    {
        var parts = path.Split('/').ToList();
        var result = new List<string>();
        foreach (var p in parts)
        {
            if (p == "..") { if (result.Count > 0) result.RemoveAt(result.Count - 1); }
            else if (p != ".") result.Add(p);
        }
        return string.Join("/", result);
    }

    private static XDocument? GetXml(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path)
                 ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;
        using var stream = entry.Open();
        try { return XDocument.Load(stream); } catch { return null; }
    }

    private static byte[]? ReadBytes(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path)
                 ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;
        using var ms = new MemoryStream();
        using var s  = entry.Open();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static float EmuToPt(long emu) => emu / 914400f * 72f;

    private static long? ParseLong(string? s)
        => long.TryParse(s, out long v) ? v : null;
}
