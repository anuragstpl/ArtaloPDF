using System.Xml.Linq;
using ArtaloPDF.Model;

namespace ArtaloPDF.Reader;

/// <summary>Parses a DocxPackage into a Document model.</summary>
internal sealed class DocxReader
{
    private readonly DocxPackage _pkg;
    private Dictionary<string, string> _rels = new(StringComparer.OrdinalIgnoreCase);
    // rId → (type, target)
    private readonly Dictionary<string, (string Type, string Target)> _relsFull
        = new(StringComparer.OrdinalIgnoreCase);

    public DocxReader(DocxPackage pkg) => _pkg = pkg;

    public Document Parse()
    {
        var doc = new Document();

        // 1. Find word document part via _rels
        string wordDocPath = ResolveDocumentPath();

        // 2. Parse word/_rels/document.xml.rels
        string relsPath = GetRelsPath(wordDocPath);
        ParseRelationships(relsPath, wordDocPath);

        // 3. Parse theme
        if (TryGetRelTarget(NS.RT_THEME, out var themePath))
            ParseTheme(doc, NormalizePath(wordDocPath, themePath!));

        // 4. Parse styles
        if (TryGetRelTarget(NS.RT_STYLES, out var stylesPath))
            ParseStyles(doc, NormalizePath(wordDocPath, stylesPath!));

        // 5. Parse numbering
        if (TryGetRelTarget(NS.RT_NUMBERING, out var numPath))
            ParseNumbering(doc, NormalizePath(wordDocPath, numPath!));

        // 6. Load media
        LoadMedia(doc);

        // 7. Parse header/footer
        ParseHeadersFooters(doc, wordDocPath);

        // 8. Parse main document body
        ParseDocumentBody(doc, wordDocPath);

        return doc;
    }

    // ── Relationship helpers ──────────────────────────────────────────────────

    // Namespace used in .rels files
    private static readonly System.Xml.Linq.XNamespace _relsNs =
        "http://schemas.openxmlformats.org/package/2006/relationships";

    private string ResolveDocumentPath()
    {
        var rootRels = _pkg.GetXml("_rels/.rels");
        if (rootRels is null) return "word/document.xml"; // fallback

        // Try with namespace first, then without (some generators omit it)
        foreach (var rel in rootRels.Descendants(_relsNs + "Relationship")
                            .Concat(rootRels.Descendants("Relationship")))
        {
            var type   = rel.Attribute("Type")?.Value ?? "";
            var target = rel.Attribute("Target")?.Value ?? "";
            if (type.EndsWith("/officeDocument", StringComparison.OrdinalIgnoreCase)
             || type == NS.RT_OFFICE_DOC)
                return target.TrimStart('/');
        }
        return "word/document.xml";
    }

    private static string GetRelsPath(string partPath)
    {
        var dir  = Path.GetDirectoryName(partPath)?.Replace('\\', '/') ?? "";
        var file = Path.GetFileName(partPath);
        return string.IsNullOrEmpty(dir)
            ? $"_rels/{file}.rels"
            : $"{dir}/_rels/{file}.rels";
    }

    private void ParseRelationships(string relsPath, string basePath)
    {
        var xdoc = _pkg.GetXml(relsPath);
        if (xdoc is null) return;

        foreach (var rel in xdoc.Descendants(_relsNs + "Relationship")
                            .Concat(xdoc.Descendants("Relationship")))
        {
            var id     = rel.Attribute("Id")?.Value     ?? "";
            var type   = rel.Attribute("Type")?.Value   ?? "";
            var target = rel.Attribute("Target")?.Value ?? "";
            var mode   = rel.Attribute("TargetMode")?.Value ?? "";

            _relsFull[id] = (type, target);
            // For external (hyperlinks), store as-is; for internal, store path
            _rels[id] = mode.Equals("External", StringComparison.OrdinalIgnoreCase)
                ? target
                : NormalizePath(basePath, target);
        }
    }

    private bool TryGetRelTarget(string relType, out string? target)
    {
        foreach (var kv in _relsFull)
        {
            if (kv.Value.Type.Equals(relType, StringComparison.OrdinalIgnoreCase))
            {
                target = kv.Value.Target;
                return true;
            }
        }
        target = null;
        return false;
    }

    private string? GetRelPath(string rId)
        => _rels.TryGetValue(rId, out var p) ? p : null;

    private static string NormalizePath(string basePart, string relative)
    {
        if (relative.StartsWith('/') || !relative.Contains('/') && !relative.Contains('\\'))
        {
            // absolute or same-dir
            var dir = Path.GetDirectoryName(basePart)?.Replace('\\', '/') ?? "word";
            relative = relative.TrimStart('/');
            // Handle ../
            if (relative.StartsWith("../"))
            {
                dir = Path.GetDirectoryName(dir)?.Replace('\\', '/') ?? "";
                relative = relative[3..];
            }
            return string.IsNullOrEmpty(dir) ? relative : $"{dir}/{relative}";
        }
        return relative.TrimStart('/');
    }

    // ── Theme ─────────────────────────────────────────────────────────────────

    private static void ParseTheme(Document doc, string themePath)
    {
        // Theme is parsed later by ThemeReader; we store raw bytes for it
        // Just record that the theme is at this path
    }

    // ── Styles ────────────────────────────────────────────────────────────────

    private void ParseStyles(Document doc, string path)
    {
        var xdoc = _pkg.GetXml(path);
        if (xdoc is null) return;

        var root = xdoc.Root!;
        var wns  = NS.W;

        // Parse docDefaults
        var docDefaults = root.Element(wns + "docDefaults");
        if (docDefaults is not null)
        {
            var rPrDef = docDefaults.Descendants(wns + "rPrDefault").FirstOrDefault()
                                    ?.Element(wns + "rPr");
            if (rPrDef is not null)
                doc.DefaultRunProps = ParseRunProperties(rPrDef);

            var pPrDef = docDefaults.Descendants(wns + "pPrDefault").FirstOrDefault()
                                    ?.Element(wns + "pPr");
            if (pPrDef is not null)
                doc.DefaultParaProps = ParseParaProperties(pPrDef);
        }

        // Parse each style
        foreach (var styleEl in root.Elements(wns + "style"))
        {
            var sd = ParseStyleDefinition(styleEl);
            doc.Styles[sd.Id] = sd;
        }
    }

    private StyleDefinition ParseStyleDefinition(XElement el)
    {
        var wns = NS.W;
        var sd  = new StyleDefinition();

        sd.Id      = el.Attr(wns + "styleId") ?? "";
        sd.Name    = el.Element(wns + "name")?.Attr(wns + "val") ?? sd.Id;
        sd.IsDefault = el.Attr(wns + "default") == "1";

        var typeStr = el.Attr(wns + "type") ?? "paragraph";
        sd.Type = typeStr switch
        {
            "paragraph"  => StyleType.Paragraph,
            "character"  => StyleType.Character,
            "table"      => StyleType.Table,
            "numbering"  => StyleType.Numbering,
            _            => StyleType.Paragraph
        };

        sd.BasedOn     = el.Element(wns + "basedOn")    ?.Attr(wns + "val");
        sd.LinkedStyle = el.Element(wns + "link")       ?.Attr(wns + "val");
        sd.NextStyle   = el.Element(wns + "next")       ?.Attr(wns + "val");

        var pPrEl = el.Element(wns + "pPr");
        if (pPrEl is not null) sd.ParaProps = ParseParaProperties(pPrEl);

        var rPrEl = el.Element(wns + "rPr");
        if (rPrEl is not null) sd.RunProps = ParseRunProperties(rPrEl);

        return sd;
    }

    // ── Numbering ─────────────────────────────────────────────────────────────

    private void ParseNumbering(Document doc, string path)
    {
        var xdoc = _pkg.GetXml(path);
        if (xdoc is null) return;

        var root = xdoc.Root!;
        var wns  = NS.W;

        // Abstract numberings
        foreach (var el in root.Elements(wns + "abstractNum"))
        {
            int abId = ParseInt(el.Attr(wns + "abstractNumId"));
            var abs  = new AbstractNumbering { AbstractNumId = abId };

            abs.NumStyleLink = el.Element(wns + "numStyleLink")?.Attr(wns + "val");
            abs.StyleLink    = el.Element(wns + "styleLink")   ?.Attr(wns + "val");

            foreach (var lvlEl in el.Elements(wns + "lvl"))
            {
                var lvl = ParseNumberingLevel(lvlEl);
                abs.Levels[lvl.Ilvl] = lvl;
            }
            doc.AbstractNumberings[abId] = abs;
        }

        // Concrete numberings
        foreach (var el in root.Elements(wns + "num"))
        {
            int numId = ParseInt(el.Attr(wns + "numId"));
            int abId  = ParseInt(el.Element(wns + "abstractNumId")?.Attr(wns + "val"));
            var num   = new ConcreteNumbering { NumId = numId, AbstractNumId = abId };

            foreach (var ovEl in el.Elements(wns + "lvlOverride"))
            {
                int ilvl = ParseInt(ovEl.Attr(wns + "ilvl"));
                var ov   = new NumberingLevelOverride { Ilvl = ilvl };
                var startEl = ovEl.Element(wns + "startOverride");
                if (startEl is not null) ov.StartAt = ParseInt(startEl.Attr(wns + "val"));
                var lvlEl = ovEl.Element(wns + "lvl");
                if (lvlEl is not null) ov.OverrideLevel = ParseNumberingLevel(lvlEl);
                num.Overrides[ilvl] = ov;
            }
            doc.ConcreteNumberings[numId] = num;
        }
    }

    private static NumberingLevel ParseNumberingLevel(XElement el)
    {
        var wns = NS.W;
        var lvl = new NumberingLevel();
        lvl.Ilvl = ParseInt(el.Attr(wns + "ilvl"));

        var fmtStr = el.Element(wns + "numFmt")?.Attr(wns + "val") ?? "decimal";
        lvl.Format = fmtStr switch
        {
            "decimal"       => NumberFormat.Decimal,
            "lowerLetter"   => NumberFormat.LowerLetter,
            "upperLetter"   => NumberFormat.UpperLetter,
            "lowerRoman"    => NumberFormat.LowerRoman,
            "upperRoman"    => NumberFormat.UpperRoman,
            "bullet"        => NumberFormat.Bullet,
            "none"          => NumberFormat.None,
            "ordinal"       => NumberFormat.Ordinal,
            "cardinalText"  => NumberFormat.CardinalText,
            "decimalZero"   => NumberFormat.DecimalZero,
            _               => NumberFormat.Decimal
        };

        lvl.LevelText = el.Element(wns + "lvlText")?.Attr(wns + "val") ?? "";

        var startEl = el.Element(wns + "start");
        lvl.StartAt = startEl is not null ? ParseInt(startEl.Attr(wns + "val")) : 1;

        var indEl = el.Element(wns + "pPr")?.Element(wns + "ind");
        if (indEl is not null)
        {
            lvl.IndentLeftPt    = TwipsToPt(ParseInt(indEl.Attr(wns + "left")));
            var hanging = indEl.Attr(wns + "hanging");
            var firstLine = indEl.Attr(wns + "firstLine");
            if (hanging != null)
                lvl.IndentHangingPt = TwipsToPt(ParseInt(hanging));
            else if (firstLine != null)
                lvl.IndentHangingPt = -TwipsToPt(ParseInt(firstLine));
        }

        var tabEl = el.Element(wns + "pPr")?.Element(wns + "tabs")?.Element(wns + "tab");
        if (tabEl is not null)
            lvl.TabStopPt = TwipsToPt(ParseInt(tabEl.Attr(wns + "pos")));

        var rPrEl = el.Element(wns + "rPr");
        if (rPrEl is not null) lvl.RunProps = ParseRunProperties(rPrEl);

        // For bullet format, extract the bullet character from lvlText
        if (lvl.Format == NumberFormat.Bullet)
        {
            lvl.BulletChar = lvl.LevelText;
            var rFontsEl = el.Element(wns + "rPr")?.Element(wns + "rFonts");
            lvl.BulletFontFamily = rFontsEl?.Attr(wns + "ascii")
                                ?? rFontsEl?.Attr(wns + "hAnsi")
                                ?? rFontsEl?.Attr(wns + "cs");
        }

        return lvl;
    }

    // ── Media ─────────────────────────────────────────────────────────────────

    private void LoadMedia(Document doc)
    {
        foreach (var kv in _relsFull)
        {
            if (!kv.Value.Type.Equals(NS.RT_IMAGE, StringComparison.OrdinalIgnoreCase)) continue;
            var rId    = kv.Key;
            var target = kv.Value.Target;
            // Normalize the path (e.g., media/image1.png → word/media/image1.png)
            var fullPath = _rels.TryGetValue(rId, out var p) ? p : "word/" + target.TrimStart('/');
            var bytes    = _pkg.GetPartBytes(fullPath);
            if (bytes is null) continue;
            doc.MediaById[Path.GetFileName(fullPath)] = bytes;
            doc.MediaByRelId[rId]                     = fullPath;
        }
    }

    // ── Headers/Footers ───────────────────────────────────────────────────────

    private void ParseHeadersFooters(Document doc, string wordDocPath)
    {
        foreach (var kv in _relsFull)
        {
            var type = kv.Value.Type;
            if (!type.Equals(NS.RT_HEADER, StringComparison.OrdinalIgnoreCase)
             && !type.Equals(NS.RT_FOOTER, StringComparison.OrdinalIgnoreCase))
                continue;

            var fullPath = _rels.TryGetValue(kv.Key, out var p) ? p
                         : NormalizePath(wordDocPath, kv.Value.Target);
            var xdoc = _pkg.GetXml(fullPath);
            if (xdoc is null) continue;

            var paragraphs = ParseParagraphList(xdoc.Root!, doc);

            if (type.Equals(NS.RT_HEADER, StringComparison.OrdinalIgnoreCase))
                doc.DefaultHeader = paragraphs;
            else
                doc.DefaultFooter = paragraphs;
        }
    }

    // ── Document body ─────────────────────────────────────────────────────────

    private void ParseDocumentBody(Document doc, string path)
    {
        var xdoc = _pkg.GetXml(path);
        if (xdoc is null) return;

        var body = xdoc.Root?.Element(NS.W + "body");
        if (body is null) return;

        foreach (var child in body.Elements())
        {
            IBodyElement? element = ParseBodyElement(child, doc);
            if (element is not null)
                doc.Body.Add(element);
            else if (child.Name == NS.W + "sectPr")
                ParseSectionProps(child, doc.Section);
        }
    }

    private IBodyElement? ParseBodyElement(XElement el, Document doc)
    {
        var name = el.Name.LocalName;
        return name switch
        {
            "p"   => ParseParagraph(el, doc),
            "tbl" => ParseTable(el, doc),
            "sdt" => ParseSdt(el, doc),
            _     => null
        };
    }

    // ── Paragraph ─────────────────────────────────────────────────────────────

    private Paragraph ParseParagraph(XElement el, Document doc)
    {
        var para = new Paragraph();
        var wns  = NS.W;

        var pPrEl = el.Element(wns + "pPr");
        if (pPrEl is not null)
            para.Properties = ParseParaProperties(pPrEl);

        // Track field state
        bool inField = false;
        string? instrText = null;

        foreach (var child in el.Elements())
        {
            var localName = child.Name.LocalName;
            switch (localName)
            {
                case "r":
                    var run = ParseRun(child, inField ? instrText : null);
                    if (run is not null) para.Runs.Add(run);
                    break;

                case "hyperlink":
                    para.Runs.AddRange(ParseHyperlink(child, doc));
                    break;

                case "fldSimple":
                    para.Runs.Add(ParseFldSimple(child));
                    break;

                case "ins":
                    // Accept inserted content
                    foreach (var insChild in child.Elements(wns + "r"))
                    {
                        var r = ParseRun(insChild, null);
                        if (r is not null) para.Runs.Add(r);
                    }
                    break;

                case "del":
                    break; // Skip deleted content

                case "sdt":
                    // Unwrap sdt content
                    var sdtContent = child.Element(wns + "sdtContent");
                    if (sdtContent is not null)
                        foreach (var sdtR in sdtContent.Elements(wns + "r"))
                        {
                            var r = ParseRun(sdtR, null);
                            if (r is not null) para.Runs.Add(r);
                        }
                    break;

                case "bookmarkStart":
                case "bookmarkEnd":
                case "proofErr":
                case "commentRangeStart":
                case "commentRangeEnd":
                    break; // Skip

                default:
                    break;
            }
        }

        return para;
    }

    private Run? ParseRun(XElement el, string? fieldInstr)
    {
        var wns = NS.W;
        var run = new Run();

        var rPrEl = el.Element(wns + "rPr");
        if (rPrEl is not null)
            run.Properties = ParseRunProperties(rPrEl);

        foreach (var child in el.Elements())
        {
            var name = child.Name.LocalName;
            switch (name)
            {
                case "t":
                    run.Kind = InlineKind.Text;
                    run.Text += child.Value;
                    break;

                case "br":
                    var typeAttr = child.Attr(wns + "type");
                    run.Kind = InlineKind.Break;
                    run.BreakKind = typeAttr switch
                    {
                        "page"   => BreakKind.Page,
                        "column" => BreakKind.Column,
                        _        => BreakKind.Line  // "textWrapping" or null = line break
                    };
                    return run;

                case "tab":
                    run.Kind = InlineKind.Tab;
                    return run;

                case "drawing":
                    var drawingRun = ParseDrawing(child);
                    if (drawingRun is not null)
                    {
                        drawingRun.Properties = run.Properties;
                        return drawingRun;
                    }
                    return null;

                case "pict":
                    return null; // VML pictures - skip for now

                case "fldChar":
                    // field delimiter - handled at paragraph level
                    return null;

                case "instrText":
                    // inline field instruction
                    return new Run
                    {
                        Kind = InlineKind.Field,
                        FieldType = ParseFieldType(child.Value.Trim()),
                        FieldResult = ParseFieldDefault(child.Value.Trim()),
                        Properties = run.Properties
                    };

                case "delText":
                    return null; // Skip deleted text
            }
        }

        // Handle complex field (instrText was in previous run)
        if (fieldInstr is not null && run.Kind == InlineKind.Text && string.IsNullOrEmpty(run.Text))
            return null;

        return run.Kind == InlineKind.Text && run.Text.Length == 0 ? null : run;
    }

    private static Run? ParseDrawing(XElement drawingEl)
    {
        var wns = NS.W;
        var wpns = NS.WP;
        var ans  = NS.A;

        // Inline drawing
        var inline = drawingEl.Element(wpns + "inline");
        if (inline is null) inline = drawingEl.Element(wpns + "anchor");
        if (inline is null) return null;

        var extentEl = inline.Element(wpns + "extent");
        long cx = 0, cy = 0;
        if (extentEl is not null)
        {
            long.TryParse(extentEl.Attribute("cx")?.Value, out cx);
            long.TryParse(extentEl.Attribute("cy")?.Value, out cy);
        }

        // Find blip rId
        var blipEl = inline.Descendants(ans + "blip").FirstOrDefault();
        if (blipEl is null) return null;

        var rns  = NS.R;
        var rId  = blipEl.Attribute(rns + "embed")?.Value ?? "";
        if (string.IsNullOrEmpty(rId)) return null;

        return new Run
        {
            Kind      = InlineKind.Image,
            ImageRelId= rId,
            WidthEmu  = cx,
            HeightEmu = cy
        };
    }

    private List<Run> ParseHyperlink(XElement el, Document doc)
    {
        var wns = NS.W;
        var runs = new List<Run>();
        foreach (var rEl in el.Descendants(wns + "r"))
        {
            var r = ParseRun(rEl, null);
            if (r is not null) runs.Add(r);
        }
        // Apply hyperlink style (blue underline) to runs that don't have explicit color
        foreach (var r in runs)
        {
            r.Properties.Underline ??= UnderlineStyle.Single;
            r.Properties.ColorHex  ??= "0563C1";
        }
        return runs;
    }

    private static Run ParseFldSimple(XElement el)
    {
        var wns   = NS.W;
        var instr = el.Attribute(NS.W + "instr")?.Value?.Trim() ?? "";
        var text  = el.Descendants(wns + "t").Aggregate("", (a, t) => a + t.Value);
        return new Run
        {
            Kind        = InlineKind.Field,
            FieldType   = ParseFieldType(instr),
            FieldResult = string.IsNullOrWhiteSpace(text) ? ParseFieldDefault(instr) : text
        };
    }

    private static string? ParseFieldType(string instr)
    {
        if (string.IsNullOrWhiteSpace(instr)) return null;
        var parts = instr.TrimStart().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0].ToUpperInvariant() : null;
    }

    private static string ParseFieldDefault(string instr)
    {
        var type = ParseFieldType(instr);
        return type switch
        {
            "PAGE"     => "1",
            "NUMPAGES" => "1",
            "DATE"     => DateTime.Today.ToShortDateString(),
            "TIME"     => DateTime.Now.ToShortTimeString(),
            _          => ""
        };
    }

    // ── Paragraph properties ──────────────────────────────────────────────────

    private static ParagraphProperties ParseParaProperties(XElement el)
    {
        var wns = NS.W;
        var pp  = new ParagraphProperties();

        pp.StyleId = el.Element(wns + "pStyle")?.Attr(wns + "val");

        var jc = el.Element(wns + "jc")?.Attr(wns + "val");
        pp.Alignment = jc switch
        {
            "center"      or "center"   => TextAlignment.Center,
            "right"       or "end"      => TextAlignment.Right,
            "both"        or "distribute"=> TextAlignment.Justify,
            _                           => TextAlignment.Left
        };

        var spEl = el.Element(wns + "spacing");
        if (spEl is not null)
        {
            var before = spEl.Attr(wns + "before");
            var after  = spEl.Attr(wns + "after");
            var line   = spEl.Attr(wns + "line");
            var lineRule = spEl.Attr(wns + "lineRule");

            if (before != null) pp.SpaceBeforePt = TwipsToPt(ParseInt(before));
            if (after  != null) pp.SpaceAfterPt  = TwipsToPt(ParseInt(after));

            if (line != null)
            {
                int lineVal = ParseInt(line);
                pp.LineSpacingAuto = lineRule != "exact" && lineRule != "atLeast";
                pp.LineSpacingRule = lineRule switch
                {
                    "exact"    => LineSpacingRule.Exact,
                    "atLeast"  => LineSpacingRule.AtLeast,
                    _          => LineSpacingRule.Auto
                };
                // For "auto" rule: value in 240ths of a line; 240 = single spacing
                if (pp.LineSpacingRule == LineSpacingRule.Auto)
                    pp.LineSpacingPt = lineVal / 240f; // ratio (1.0 = single, 1.5, 2.0, etc.)
                else
                    pp.LineSpacingPt = TwipsToPt(lineVal); // exact points
            }
        }

        var indEl = el.Element(wns + "ind");
        if (indEl is not null)
        {
            var left   = indEl.Attr(wns + "left")      ?? indEl.Attr(wns + "start");
            var right  = indEl.Attr(wns + "right")     ?? indEl.Attr(wns + "end");
            var first  = indEl.Attr(wns + "firstLine");
            var hang   = indEl.Attr(wns + "hanging");

            if (left  != null) pp.IndentLeftPt  = TwipsToPt(ParseInt(left));
            if (right != null) pp.IndentRightPt = TwipsToPt(ParseInt(right));
            if (first != null) pp.IndentFirstLinePt =  TwipsToPt(ParseInt(first));
            if (hang  != null) pp.IndentFirstLinePt = -TwipsToPt(ParseInt(hang));
        }

        var numEl = el.Element(wns + "numPr");
        if (numEl is not null)
        {
            pp.NumId = ParseInt(numEl.Element(wns + "numId")?.Attr(wns + "val"));
            pp.Ilvl  = ParseInt(numEl.Element(wns + "ilvl")?.Attr(wns + "val"));
        }

        pp.PageBreakBefore = el.Element(wns + "pageBreakBefore") is not null;
        pp.KeepWithNext    = el.Element(wns + "keepNext")        is not null;
        pp.KeepLines       = el.Element(wns + "keepLines")       is not null;
        pp.ContextualSpacing=el.Element(wns + "contextualSpacing")is not null;
        pp.SuppressAutoHyphens = el.Element(wns + "suppressAutoHyphens") is not null;

        // Outline level (for headings)
        pp.OutlineLevel = el.Element(wns + "outlineLvl")?.Attr(wns + "val");

        // Paragraph borders
        var bdrEl = el.Element(wns + "pBdr");
        if (bdrEl is not null) pp.Borders = ParseParagraphBorder(bdrEl);

        // Shading
        var shdEl = el.Element(wns + "shd");
        if (shdEl is not null) pp.Shading = ParseShading(shdEl);

        // Tab stops
        var tabsEl = el.Element(wns + "tabs");
        if (tabsEl is not null)
        {
            foreach (var tabEl in tabsEl.Elements(wns + "tab"))
            {
                var pos = tabEl.Attr(wns + "pos");
                if (pos is null) continue;
                var ts = new TabStop
                {
                    PositionPt = TwipsToPt(ParseInt(pos)),
                    Alignment  = tabEl.Attr(wns + "val") switch
                    {
                        "center"  => TabAlignment.Center,
                        "right"   or "end" => TabAlignment.Right,
                        "decimal" => TabAlignment.Decimal,
                        "bar"     => TabAlignment.Bar,
                        _         => TabAlignment.Left
                    }
                };
                var leader = tabEl.Attr(wns + "leader");
                ts.LeaderChar = leader switch
                {
                    "dot"   or "middleDot" => '.',
                    "hyphen"               => '-',
                    "underscore"           => '_',
                    _                      => ' '
                };
                pp.TabStops.Add(ts);
            }
        }

        // Run properties on paragraph (affects entire paragraph's run defaults)
        var rPrEl = el.Element(wns + "rPr");
        if (rPrEl is not null) pp.RunProps = ParseRunProperties(rPrEl);

        return pp;
    }

    // ── Run properties ────────────────────────────────────────────────────────

    internal static RunProperties ParseRunProperties(XElement el)
    {
        var wns = NS.W;
        var rp  = new RunProperties();

        rp.StyleId = el.Element(wns + "rStyle")?.Attr(wns + "val");

        var fontsEl = el.Element(wns + "rFonts");
        if (fontsEl is not null)
        {
            rp.FontFamilyAscii    = fontsEl.Attr(wns + "ascii") ?? fontsEl.Attr(wns + "hAnsi");
            rp.FontFamilyEastAsia = fontsEl.Attr(wns + "eastAsia");
            rp.FontFamily         = fontsEl.Attr(wns + "cs") ?? rp.FontFamilyAscii;
            // Theme font overrides the concrete font
            var themeFont = fontsEl.Attr(wns + "asciiTheme") ?? fontsEl.Attr(wns + "hAnsiTheme");
            if (themeFont is not null) rp.ThemeColor ??= themeFont; // reuse ThemeColor for now
        }

        var szEl = el.Element(wns + "sz");
        if (szEl is not null && int.TryParse(szEl.Attr(wns + "val"), out int sz))
            rp.FontSizePt = sz / 2f; // half-points

        var szCsEl = el.Element(wns + "szCs");
        if (szCsEl is not null && rp.FontSizePt is null && int.TryParse(szCsEl.Attr(wns + "val"), out int szcs))
            rp.FontSizePt = szcs / 2f;

        rp.Bold           = ParseToggle(el.Element(wns + "b")   , wns);
        rp.Italic         = ParseToggle(el.Element(wns + "i")   , wns);
        rp.Strikethrough  = ParseToggle(el.Element(wns + "strike"), wns);
        rp.DoubleStrikethrough = ParseToggle(el.Element(wns + "dstrike"), wns);
        rp.Caps           = ParseToggle(el.Element(wns + "caps") , wns);
        rp.SmallCaps      = ParseToggle(el.Element(wns + "smallCaps"), wns);
        rp.Hidden         = ParseToggle(el.Element(wns + "vanish"), wns);

        var uEl = el.Element(wns + "u");
        if (uEl is not null)
        {
            var uVal = uEl.Attr(wns + "val") ?? "single";
            rp.Underline = uVal == "none" ? UnderlineStyle.None : uVal switch
            {
                "single"     => UnderlineStyle.Single,
                "double"     => UnderlineStyle.Double,
                "thick"      => UnderlineStyle.Thick,
                "dotted"     => UnderlineStyle.Dotted,
                "dash"       => UnderlineStyle.Dash,
                "wave"       => UnderlineStyle.Wave,
                _            => UnderlineStyle.Single
            };
        }

        var vaEl = el.Element(wns + "vertAlign");
        if (vaEl is not null)
        {
            rp.VerticalAlign = vaEl.Attr(wns + "val") switch
            {
                "superscript" => VerticalAlign.Superscript,
                "subscript"   => VerticalAlign.Subscript,
                _             => VerticalAlign.Baseline
            };
        }

        // Color
        var colorEl = el.Element(wns + "color");
        if (colorEl is not null)
        {
            rp.ColorHex   = colorEl.Attr(wns + "val");
            rp.ThemeColor = colorEl.Attr(wns + "themeColor");
            rp.ThemeTint  = colorEl.Attr(wns + "themeTint");
            rp.ThemeShade = colorEl.Attr(wns + "themeShade");
        }

        // Highlight
        var hlEl = el.Element(wns + "highlight");
        if (hlEl is not null) rp.HighlightColor = hlEl.Attr(wns + "val");

        // Shading
        var shdEl = el.Element(wns + "shd");
        if (shdEl is not null) rp.ShadingFillHex = ParseShading(shdEl)?.FillHex;

        // Character spacing (w:spacing is in twentieths of a point)
        var spEl = el.Element(wns + "spacing");
        if (spEl is not null && int.TryParse(spEl.Attr(wns + "val"), out int spacing))
            rp.CharSpacingPt = spacing / 20f;

        return rp;
    }

    private static bool? ParseToggle(XElement? el, XNamespace wns)
    {
        if (el is null) return null;
        var val = el.Attribute(wns + "val")?.Value;
        if (val is null) return true;  // presence without val = true
        return val != "0" && val != "false";
    }

    private static ParagraphBorder ParseParagraphBorder(XElement el)
    {
        var wns = NS.W;
        var b   = new ParagraphBorder();

        void ReadBorder(XElement? bEl, ref BorderStyle style, ref float width, ref string? color)
        {
            if (bEl is null) return;
            style = bEl.Attr(wns + "val") switch
            {
                "single"  or "thin" => BorderStyle.Single,
                "thick"             => BorderStyle.Thick,
                "double"            => BorderStyle.Double,
                "dotted"            => BorderStyle.Dotted,
                "dashed"            => BorderStyle.Dashed,
                _                   => BorderStyle.None
            };
            var szVal = bEl.Attr(wns + "sz");
            if (szVal is not null && int.TryParse(szVal, out int sz)) width = sz / 8f; // eighths of pt
            color = bEl.Attr(wns + "color");
        }

        var topStyle = b.TopStyle; var topW = b.TopWidthPt; var topC = b.TopColorHex;
        ReadBorder(el.Element(wns + "top"),    ref topStyle, ref topW, ref topC);
        b.TopStyle = topStyle; b.TopWidthPt = topW; b.TopColorHex = topC;

        var botStyle = b.BottomStyle; var botW = b.BottomWidthPt; var botC = b.BottomColorHex;
        ReadBorder(el.Element(wns + "bottom"), ref botStyle, ref botW, ref botC);
        b.BottomStyle = botStyle; b.BottomWidthPt = botW; b.BottomColorHex = botC;

        var leftStyle = b.LeftStyle; var leftW = b.LeftWidthPt; var leftC = b.LeftColorHex;
        ReadBorder(el.Element(wns + "left"),   ref leftStyle, ref leftW, ref leftC);
        b.LeftStyle = leftStyle; b.LeftWidthPt = leftW; b.LeftColorHex = leftC;

        var rightStyle = b.RightStyle; var rightW = b.RightWidthPt; var rightC = b.RightColorHex;
        ReadBorder(el.Element(wns + "right"),  ref rightStyle, ref rightW, ref rightC);
        b.RightStyle = rightStyle; b.RightWidthPt = rightW; b.RightColorHex = rightC;

        return b;
    }

    private static Shading ParseShading(XElement el)
    {
        var wns = NS.W;
        return new Shading
        {
            FillHex    = el.Attr(wns + "fill"),
            ColorHex   = el.Attr(wns + "color"),
            Pattern    = el.Attr(wns + "val"),
            ThemeColor = el.Attr(wns + "themeColor"),
            ThemeFill  = el.Attr(wns + "themeFill")
        };
    }

    // ── Table ─────────────────────────────────────────────────────────────────

    private Table ParseTable(XElement el, Document doc)
    {
        var wns   = NS.W;
        var table = new Table();

        var tPrEl = el.Element(wns + "tblPr");
        if (tPrEl is not null) table.Properties = ParseTableProperties(tPrEl);

        // Grid
        var grid = el.Element(wns + "tblGrid");
        if (grid is not null)
        {
            foreach (var col in grid.Elements(wns + "gridCol"))
            {
                var wAttr = col.Attr(wns + "w");
                table.GridColWidthsPt.Add(TwipsToPt(ParseInt(wAttr)));
            }
        }

        foreach (var rowEl in el.Elements(wns + "tr"))
            table.Rows.Add(ParseTableRow(rowEl, doc));

        return table;
    }

    private static TableProperties ParseTableProperties(XElement el)
    {
        var wns = NS.W;
        var tp  = new TableProperties();

        var tblW = el.Element(wns + "tblW");
        if (tblW is not null)
        {
            var wType = tblW.Attr(wns + "type");
            var wVal  = tblW.Attr(wns + "w");
            tp.WidthUnit = wType switch
            {
                "dxa" => TableWidthUnit.Dxa,
                "pct" => TableWidthUnit.Pct,
                "auto"=> TableWidthUnit.Auto,
                "nil" => TableWidthUnit.Nil,
                _     => TableWidthUnit.Auto
            };
            if (wVal is not null && int.TryParse(wVal, out int wv))
                tp.WidthPt = tp.WidthUnit == TableWidthUnit.Pct ? wv / 50f : TwipsToPt(wv);
        }

        var tblInd = el.Element(wns + "tblInd");
        if (tblInd is not null)
            tp.LeftIndentPt = TwipsToPt(ParseInt(tblInd.Attr(wns + "w")));

        var bdrEl = el.Element(wns + "tblBorders");
        if (bdrEl is not null) tp.Borders = ParseTableBorders(bdrEl);

        var shdEl = el.Element(wns + "shd");
        if (shdEl is not null) tp.Shading = ParseShading(shdEl);

        return tp;
    }

    private TableRow ParseTableRow(XElement el, Document doc)
    {
        var wns = NS.W;
        var row = new TableRow();

        var trPrEl = el.Element(wns + "trPr");
        if (trPrEl is not null)
        {
            row.IsHeader  = trPrEl.Element(wns + "tblHeader") is not null;
            row.CantSplit = trPrEl.Element(wns + "cantSplit") is not null;
            var trH = trPrEl.Element(wns + "trHeight");
            if (trH is not null)
            {
                row.HeightPt    = TwipsToPt(ParseInt(trH.Attr(wns + "val")));
                row.HeightExact = trH.Attr(wns + "hRule") == "exact";
            }
        }

        foreach (var cellEl in el.Elements(wns + "tc"))
            row.Cells.Add(ParseTableCell(cellEl, doc));

        return row;
    }

    private TableCell ParseTableCell(XElement el, Document doc)
    {
        var wns  = NS.W;
        var cell = new TableCell();

        var tcPrEl = el.Element(wns + "tcPr");
        if (tcPrEl is not null) cell.Properties = ParseTableCellProperties(tcPrEl);

        foreach (var child in el.Elements())
        {
            var be = ParseBodyElement(child, doc);
            if (be is not null) cell.Content.Add(be);
        }

        return cell;
    }

    private static TableCellProperties ParseTableCellProperties(XElement el)
    {
        var wns = NS.W;
        var cp  = new TableCellProperties();

        var tcW = el.Element(wns + "tcW");
        if (tcW is not null)
        {
            var wType = tcW.Attr(wns + "type");
            cp.WidthUnit = wType switch
            {
                "dxa" => TableWidthUnit.Dxa,
                "pct" => TableWidthUnit.Pct,
                "auto"=> TableWidthUnit.Auto,
                "nil" => TableWidthUnit.Nil,
                _     => TableWidthUnit.Dxa
            };
            if (int.TryParse(tcW.Attr(wns + "w"), out int wv))
                cp.WidthPt = cp.WidthUnit == TableWidthUnit.Pct ? wv / 50f : TwipsToPt(wv);
        }

        cp.GridSpan = ParseInt(el.Element(wns + "gridSpan")?.Attr(wns + "val"), defaultVal: 1);

        var vMerge = el.Element(wns + "vMerge");
        if (vMerge is not null)
        {
            var restartVal = vMerge.Attr(wns + "val");
            cp.VMergeStart    = restartVal == "restart";
            cp.VMergeContinue = restartVal is null || restartVal == "";
        }

        var shdEl = el.Element(wns + "shd");
        if (shdEl is not null) cp.Shading = ParseShading(shdEl);

        var bdrEl = el.Element(wns + "tcBorders");
        if (bdrEl is not null) cp.Borders = ParseTableBorders(bdrEl);

        var marEl = el.Element(wns + "tcMar");
        if (marEl is not null)
        {
            var top    = marEl.Element(wns + "top")   ?.Attr(wns + "w");
            var bottom = marEl.Element(wns + "bottom")?.Attr(wns + "w");
            var left   = marEl.Element(wns + "left")  ?.Attr(wns + "w") ?? marEl.Element(wns + "start")?.Attr(wns + "w");
            var right  = marEl.Element(wns + "right") ?.Attr(wns + "w") ?? marEl.Element(wns + "end")?.Attr(wns + "w");
            if (top    is not null) cp.PaddingTopPt    = TwipsToPt(ParseInt(top));
            if (bottom is not null) cp.PaddingBottomPt = TwipsToPt(ParseInt(bottom));
            if (left   is not null) cp.PaddingLeftPt   = TwipsToPt(ParseInt(left));
            if (right  is not null) cp.PaddingRightPt  = TwipsToPt(ParseInt(right));
        }

        var vAlignEl = el.Element(wns + "vAlign");
        if (vAlignEl is not null)
        {
            cp.VerticalAlign = vAlignEl.Attr(wns + "val") switch
            {
                "center"  => TextAlignment.Center,
                "bottom"  => TextAlignment.Right,  // reuse Right as "bottom"
                _         => TextAlignment.Left     // "top" = default
            };
        }

        cp.NoWrap = el.Element(wns + "noWrap") is not null;

        return cp;
    }

    private static TableBorders ParseTableBorders(XElement el)
    {
        var wns = NS.W;
        var tb  = new TableBorders();

        TableBorderLine? ReadLine(XElement? bEl)
        {
            if (bEl is null) return null;
            var val = bEl.Attr(wns + "val") ?? "none";
            if (val == "none" || val == "nil") return null;
            var tbl = new TableBorderLine();
            tbl.Style = val switch
            {
                "single" or "thin" => BorderStyle.Single,
                "thick"            => BorderStyle.Thick,
                "double"           => BorderStyle.Double,
                "dotted"           => BorderStyle.Dotted,
                "dashed"           => BorderStyle.Dashed,
                _                  => BorderStyle.Single
            };
            if (int.TryParse(bEl.Attr(wns + "sz"), out int sz)) tbl.WidthPt = sz / 8f;
            tbl.ColorHex = bEl.Attr(wns + "color");
            return tbl;
        }

        tb.Top    = ReadLine(el.Element(wns + "top"));
        tb.Bottom = ReadLine(el.Element(wns + "bottom"));
        tb.Left   = ReadLine(el.Element(wns + "left")   ?? el.Element(wns + "start"));
        tb.Right  = ReadLine(el.Element(wns + "right")  ?? el.Element(wns + "end"));
        tb.InsideH= ReadLine(el.Element(wns + "insideH"));
        tb.InsideV= ReadLine(el.Element(wns + "insideV"));

        return tb;
    }

    // ── SDT ───────────────────────────────────────────────────────────────────

    private IBodyElement? ParseSdt(XElement el, Document doc)
    {
        var contentEl = el.Element(NS.W + "sdtContent");
        if (contentEl is null) return null;

        // SDT content may contain paragraphs or table rows; we handle paragraphs
        foreach (var child in contentEl.Elements())
        {
            var be = ParseBodyElement(child, doc);
            if (be is not null) return be;
        }
        return null;
    }

    // ── Section properties ────────────────────────────────────────────────────

    private static void ParseSectionProps(XElement el, SectionProperties sec)
    {
        var wns = NS.W;

        var pgSz = el.Element(wns + "pgSz");
        if (pgSz is not null)
        {
            var w = ParseInt(pgSz.Attr(wns + "w"));
            var h = ParseInt(pgSz.Attr(wns + "h"));
            if (w > 0) sec.PageWidthPt  = TwipsToPt(w);
            if (h > 0) sec.PageHeightPt = TwipsToPt(h);
            sec.LandscapeOrientation = pgSz.Attr(wns + "orient") == "landscape";
        }

        var pgMar = el.Element(wns + "pgMar");
        if (pgMar is not null)
        {
            var top    = pgMar.Attr(wns + "top");
            var bottom = pgMar.Attr(wns + "bottom");
            var left   = pgMar.Attr(wns + "left")  ?? pgMar.Attr(wns + "start");
            var right  = pgMar.Attr(wns + "right") ?? pgMar.Attr(wns + "end");
            var header = pgMar.Attr(wns + "header");
            var footer = pgMar.Attr(wns + "footer");

            if (top    is not null) sec.MarginTopPt    = TwipsToPt(ParseInt(top));
            if (bottom is not null) sec.MarginBottomPt = TwipsToPt(ParseInt(bottom));
            if (left   is not null) sec.MarginLeftPt   = TwipsToPt(ParseInt(left));
            if (right  is not null) sec.MarginRightPt  = TwipsToPt(ParseInt(right));
            if (header is not null) sec.HeaderDistPt   = TwipsToPt(ParseInt(header));
            if (footer is not null) sec.FooterDistPt   = TwipsToPt(ParseInt(footer));
        }

        var titlePg = el.Element(wns + "titlePg");
        sec.DifferentFirstPage = titlePg is not null;
    }

    // ── Paragraph list helper ─────────────────────────────────────────────────

    private List<Paragraph> ParseParagraphList(XElement root, Document doc)
    {
        var result = new List<Paragraph>();
        foreach (var el in root.Elements(NS.W + "p"))
            result.Add(ParseParagraph(el, doc));
        return result;
    }

    // ── Utilities ─────────────────────────────────────────────────────────────

    private static float TwipsToPt(int twips) => twips / 20f;

    private static int ParseInt(string? s, int defaultVal = 0)
        => int.TryParse(s, out int v) ? v : defaultVal;
}

internal static class XElementExtensions
{
    public static string? Attr(this XElement el, XName name)
        => el.Attribute(name)?.Value;
}
