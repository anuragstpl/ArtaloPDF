using System.Text;
using ArtaloPDF.Fonts;
using ArtaloPDF.Images;
using ArtaloPDF.Layout;

namespace ArtaloPDF.Converters;

// ═══════════════════════════════════════════════════════════════════════════════
// Mini HTML Tokenizer / Parser
// ═══════════════════════════════════════════════════════════════════════════════

internal enum TokenKind { Text, OpenTag, CloseTag, SelfClose }

internal sealed class HtmlToken
{
    public TokenKind                     Kind  { get; }
    public string                        Name  { get; }   // tag name, lower-case
    public string                        Value { get; }   // raw text for Text tokens
    public Dictionary<string, string>    Attrs { get; }

    private HtmlToken(TokenKind kind, string name, string value, Dictionary<string, string> attrs)
    {
        Kind  = kind;
        Name  = name;
        Value = value;
        Attrs = attrs;
    }

    public static HtmlToken Text(string text)
        => new(TokenKind.Text, string.Empty, text, new());

    public static HtmlToken Open(string name, Dictionary<string, string> attrs)
        => new(TokenKind.OpenTag, name, string.Empty, attrs);

    public static HtmlToken Close(string name)
        => new(TokenKind.CloseTag, name, string.Empty, new());

    public static HtmlToken SelfClose(string name, Dictionary<string, string> attrs)
        => new(TokenKind.SelfClose, name, string.Empty, attrs);
}

internal sealed class HtmlTokenizer
{
    private readonly string _html;
    private int _pos;

    public HtmlTokenizer(string html) { _html = html; _pos = 0; }

    public List<HtmlToken> Tokenize()
    {
        var tokens = new List<HtmlToken>();
        while (_pos < _html.Length)
        {
            if (_html[_pos] == '<')
                tokens.Add(ReadTag());
            else
                tokens.Add(ReadText());
        }
        return tokens;
    }

    private HtmlToken ReadText()
    {
        var sb  = new StringBuilder();
        while (_pos < _html.Length && _html[_pos] != '<')
            sb.Append(_html[_pos++]);
        return HtmlToken.Text(DecodeEntities(sb.ToString()));
    }

    private HtmlToken ReadTag()
    {
        _pos++; // skip '<'
        SkipWhitespace();
        if (_pos >= _html.Length) return HtmlToken.Text("<");

        // Comment <!-- ... -->
        if (_pos + 3 < _html.Length && _html.Substring(_pos, 3) == "!--")
        {
            _pos += 3;
            int end = _html.IndexOf("-->", _pos, StringComparison.Ordinal);
            _pos = end >= 0 ? end + 3 : _html.Length;
            return HtmlToken.Text(string.Empty);
        }

        // DOCTYPE
        if (_pos < _html.Length && _html[_pos] == '!')
        {
            int end = _html.IndexOf('>', _pos);
            _pos = end >= 0 ? end + 1 : _html.Length;
            return HtmlToken.Text(string.Empty);
        }

        bool isClose = _pos < _html.Length && _html[_pos] == '/';
        if (isClose) _pos++;

        string name = ReadIdent().ToLowerInvariant();
        SkipWhitespace();

        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (_pos < _html.Length && _html[_pos] != '>' && _html[_pos] != '/')
        {
            string attrName = ReadIdent().ToLowerInvariant();
            SkipWhitespace();
            if (_pos < _html.Length && _html[_pos] == '=')
            {
                _pos++;
                SkipWhitespace();
                string val = ReadAttrValue();
                if (!string.IsNullOrEmpty(attrName))
                    attrs[attrName] = DecodeEntities(val);
            }
            else if (!string.IsNullOrEmpty(attrName))
            {
                attrs[attrName] = attrName;
            }
            SkipWhitespace();
        }

        bool selfClose = _pos < _html.Length && _html[_pos] == '/';
        if (selfClose) _pos++;
        if (_pos < _html.Length && _html[_pos] == '>') _pos++;

        if (isClose)  return HtmlToken.Close(name);
        if (selfClose) return HtmlToken.SelfClose(name, attrs);
        return HtmlToken.Open(name, attrs);
    }

    private string ReadIdent()
    {
        var sb = new StringBuilder();
        while (_pos < _html.Length && !char.IsWhiteSpace(_html[_pos])
               && _html[_pos] != '>' && _html[_pos] != '/' && _html[_pos] != '=')
            sb.Append(_html[_pos++]);
        return sb.ToString();
    }

    private string ReadAttrValue()
    {
        if (_pos >= _html.Length) return string.Empty;
        char quote = _html[_pos];
        if (quote == '"' || quote == '\'')
        {
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _html.Length && _html[_pos] != quote)
                sb.Append(_html[_pos++]);
            if (_pos < _html.Length) _pos++; // skip closing quote
            return sb.ToString();
        }
        // Unquoted
        var sb2 = new StringBuilder();
        while (_pos < _html.Length && !char.IsWhiteSpace(_html[_pos]) && _html[_pos] != '>')
            sb2.Append(_html[_pos++]);
        return sb2.ToString();
    }

    private void SkipWhitespace()
    {
        while (_pos < _html.Length && char.IsWhiteSpace(_html[_pos])) _pos++;
    }

    internal static string DecodeEntities(string s)
    {
        if (!s.Contains('&')) return s;
        var sb  = new StringBuilder(s.Length);
        int i   = 0;
        while (i < s.Length)
        {
            if (s[i] != '&')
            {
                sb.Append(s[i++]);
                continue;
            }
            int semi = s.IndexOf(';', i + 1);
            if (semi < 0)
            {
                sb.Append(s[i++]);
                continue;
            }
            string entity = s.Substring(i + 1, semi - i - 1);
            string replacement = entity switch
            {
                "amp"  => "&",
                "lt"   => "<",
                "gt"   => ">",
                "nbsp" => "\u00A0",
                "quot" => "\"",
                "apos" => "'",
                "copy" => "©",
                "reg"  => "®",
                "trade"=> "™",
                "mdash"=> "—",
                "ndash"=> "–",
                "laquo"=> "«",
                "raquo"=> "»",
                "hellip"=>"…",
                _      => TryNumericEntity(entity)
            };
            sb.Append(replacement);
            i = semi + 1;
        }
        return sb.ToString();
    }

    private static string TryNumericEntity(string entity)
    {
        if (entity.StartsWith("#x", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(entity.Substring(2), System.Globalization.NumberStyles.HexNumber,
                             null, out int cp) && cp > 0)
                return char.ConvertFromUtf32(cp);
        }
        else if (entity.StartsWith("#"))
        {
            if (int.TryParse(entity.Substring(1), out int cp) && cp > 0)
                return char.ConvertFromUtf32(cp);
        }
        return $"&{entity};";
    }
}

// ── Node tree ─────────────────────────────────────────────────────────────────

internal enum HtmlNodeKind { Text, Element }

internal sealed class HtmlNode
{
    public HtmlNodeKind              Kind     { get; }
    public string                    Name     { get; }   // tag name, lower-case
    public string                    Text     { get; }
    public Dictionary<string, string> Attrs   { get; }
    public List<HtmlNode>            Children { get; } = new();

    private HtmlNode(HtmlNodeKind kind, string name, string text, Dictionary<string, string> attrs)
    {
        Kind  = kind;
        Name  = name;
        Text  = text;
        Attrs = attrs;
    }

    public static HtmlNode TextNode(string text)
        => new(HtmlNodeKind.Text, string.Empty, text, new());

    public static HtmlNode ElementNode(string name, Dictionary<string, string> attrs)
        => new(HtmlNodeKind.Element, name, string.Empty, attrs);
}

internal sealed class HtmlParser
{
    private static readonly HashSet<string> _voidElements = new(StringComparer.OrdinalIgnoreCase)
        { "br","hr","img","input","meta","link","area","base","col","embed","param","source","track","wbr" };

    private readonly List<HtmlToken> _tokens;
    private int _pos;

    public HtmlParser(List<HtmlToken> tokens) { _tokens = tokens; _pos = 0; }

    public HtmlNode Parse()
    {
        var root = HtmlNode.ElementNode("root", new());
        ParseChildren(root, string.Empty);
        return root;
    }

    private void ParseChildren(HtmlNode parent, string stopTag)
    {
        while (_pos < _tokens.Count)
        {
            var tok = _tokens[_pos];
            if (tok.Kind == TokenKind.CloseTag)
            {
                if (stopTag.Length == 0 || tok.Name == stopTag)
                { _pos++; return; }
                // mismatched close tag — skip it
                _pos++;
                continue;
            }
            if (tok.Kind == TokenKind.Text)
            {
                _pos++;
                if (!string.IsNullOrEmpty(tok.Value))
                    parent.Children.Add(HtmlNode.TextNode(tok.Value));
                continue;
            }
            if (tok.Kind == TokenKind.SelfClose || _voidElements.Contains(tok.Name))
            {
                _pos++;
                var child = HtmlNode.ElementNode(tok.Name, tok.Attrs);
                parent.Children.Add(child);
                continue;
            }
            if (tok.Kind == TokenKind.OpenTag)
            {
                _pos++;
                var child = HtmlNode.ElementNode(tok.Name, tok.Attrs);
                parent.Children.Add(child);
                ParseChildren(child, tok.Name);
                continue;
            }
            _pos++;
        }
    }
}

// ═══════════════════════════════════════════════════════════════════════════════
// HTML Converter
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>Converts HTML (.html, .htm) files to PDF layout pages.</summary>
public sealed class HtmlConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions => new[] { ".html", ".htm" };

    // Rendering state threaded through layout
    private ConversionOptions _opts = null!;
    private ArtaloPDF.Model.Document _doc = null!;
    private List<LayoutPage> _pages = null!;
    private LayoutPage _page = null!;

    private float _pageW;
    private float _pageH;
    private float _marginTop;
    private float _marginBottom;
    private float _marginLeft;
    private float _contentWidth;
    private float _y;        // current baseline Y (PDF coords, descending)
    private int   _imgCounter;

    // Inline style stack
    private readonly Stack<InlineStyle> _styleStack = new();
    private int _listDepth;
    private int _olCounter;
    private bool _inPre;
    private bool _inSkip;  // script/style — skip content

    private record InlineStyle(
        string FontFamily,
        float  FontSize,
        bool   Bold,
        bool   Italic,
        bool   Underline,
        bool   Strikethrough,
        string ColorHex,
        bool   IsLink);

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        _opts         = options;
        _doc          = new ArtaloPDF.Model.Document();
        _pages        = new List<LayoutPage>();
        _imgCounter   = 0;
        _listDepth    = 0;
        _olCounter    = 0;
        _inPre        = false;
        _inSkip       = false;
        _styleStack.Clear();

        _pageW         = options.PageWidthPt;
        _pageH         = options.PageHeightPt;
        _marginTop     = options.MarginTopPt;
        _marginBottom  = options.MarginBottomPt;
        _marginLeft    = options.MarginLeftPt;
        _contentWidth  = _pageW - _marginLeft - options.MarginRightPt;

        // Push base style
        _styleStack.Push(new InlineStyle(
            options.DefaultFontFamily,
            options.DefaultFontSizePt,
            false, false, false, false,
            "000000",
            false));

        StartNewPage();

        // Parse HTML
        string html     = File.ReadAllText(inputPath, DetectEncoding(inputPath));
        var    tokenizer = new HtmlTokenizer(html);
        var    tokens    = tokenizer.Tokenize();
        var    parser    = new HtmlParser(tokens);
        var    root      = parser.Parse();

        string? htmlDir = Path.GetDirectoryName(Path.GetFullPath(inputPath));
        RenderNode(root, htmlDir ?? string.Empty);

        if (_pages.Count == 0) StartNewPage();

        return new ConversionResult { Pages = _pages, Document = _doc };
    }

    // ── Page management ───────────────────────────────────────────────────────

    private void StartNewPage()
    {
        _page = new LayoutPage
        {
            PageNumber = _pages.Count + 1,
            Width      = _pageW,
            Height     = _pageH
        };
        _pages.Add(_page);
        _y = _pageH - _marginTop;
    }

    private void EnsureSpace(float needed)
    {
        if (_y - needed < _marginBottom)
            StartNewPage();
    }

    // ── Node rendering ────────────────────────────────────────────────────────

    private void RenderNode(HtmlNode node, string htmlDir)
    {
        if (node.Kind == HtmlNodeKind.Text)
        {
            if (!_inSkip)
                EmitInlineText(node.Text);
            return;
        }

        switch (node.Name)
        {
            // Skip
            case "head":
            case "script":
            case "style":
                return;

            case "html":
            case "body":
            case "root":
                RenderChildren(node, htmlDir);
                return;

            case "title":
                return;

            // Headings
            case "h1": RenderHeading(node, htmlDir, 24f); return;
            case "h2": RenderHeading(node, htmlDir, 20f); return;
            case "h3": RenderHeading(node, htmlDir, 18f); return;
            case "h4": RenderHeading(node, htmlDir, 16f); return;
            case "h5": RenderHeading(node, htmlDir, 14f); return;
            case "h6": RenderHeading(node, htmlDir, 12f); return;

            // Block paragraphs
            case "p":
            case "div":
            case "section":
            case "article":
            case "header":
            case "footer":
            case "main":
            case "nav":
            case "aside":
                RenderBlock(node, htmlDir, spaceBefore: 0f, spaceAfter: 6f);
                return;

            // Horizontal rule
            case "hr":
                RenderHr();
                return;

            // Line break
            case "br":
                EmitLineBreak();
                return;

            // Inline formatting
            case "b":
            case "strong":
                PushStyle(bold: true);
                RenderChildren(node, htmlDir);
                PopStyle();
                return;

            case "i":
            case "em":
                PushStyle(italic: true);
                RenderChildren(node, htmlDir);
                PopStyle();
                return;

            case "u":
                PushStyle(underline: true);
                RenderChildren(node, htmlDir);
                PopStyle();
                return;

            case "s":
            case "strike":
            case "del":
                PushStyle(strikethrough: true);
                RenderChildren(node, htmlDir);
                PopStyle();
                return;

            case "a":
            {
                PushStyle(colorHex: "0000EE", underline: true, isLink: true);
                RenderChildren(node, htmlDir);
                PopStyle();
                return;
            }

            case "span":
                RenderSpan(node, htmlDir);
                return;

            case "pre":
            case "code":
                RenderPre(node, htmlDir);
                return;

            // Lists
            case "ul":
                _listDepth++;
                RenderChildren(node, htmlDir);
                _listDepth--;
                if (_listDepth == 0) AddVerticalSpace(6f);
                return;

            case "ol":
            {
                int savedCounter = _olCounter;
                _olCounter = 0;
                _listDepth++;
                RenderChildren(node, htmlDir);
                _listDepth--;
                _olCounter = savedCounter;
                if (_listDepth == 0) AddVerticalSpace(6f);
                return;
            }

            case "li":
                RenderListItem(node, htmlDir);
                return;

            // Table
            case "table":
                RenderTable(node, htmlDir);
                return;

            // Image
            case "img":
                RenderImg(node, htmlDir);
                return;

            default:
                // Unknown/generic — render children inline
                RenderChildren(node, htmlDir);
                return;
        }
    }

    private void RenderChildren(HtmlNode node, string htmlDir)
    {
        foreach (var child in node.Children)
            RenderNode(child, htmlDir);
    }

    // ── Heading ───────────────────────────────────────────────────────────────

    private void RenderHeading(HtmlNode node, string htmlDir, float fontSize)
    {
        // Space before
        AddVerticalSpace(fontSize * 0.5f);

        PushStyleExplicit(cur => cur with
        {
            FontSize  = fontSize,
            Bold      = true,
            ColorHex  = "000000"
        });

        // Render heading as block paragraph
        var lineBuffer = new InlineBuffer(this);
        CollectInline(node, htmlDir, lineBuffer);
        lineBuffer.Flush();

        PopStyle();
        AddVerticalSpace(fontSize * 0.3f);
    }

    // ── Block paragraph ───────────────────────────────────────────────────────

    private void RenderBlock(HtmlNode node, string htmlDir, float spaceBefore, float spaceAfter)
    {
        if (spaceBefore > 0f) AddVerticalSpace(spaceBefore);

        var lineBuffer = new InlineBuffer(this);
        CollectInline(node, htmlDir, lineBuffer);
        lineBuffer.Flush();

        if (spaceAfter > 0f) AddVerticalSpace(spaceAfter);
    }

    // ── HR ────────────────────────────────────────────────────────────────────

    private void RenderHr()
    {
        AddVerticalSpace(6f);
        float ruleY = _y - 3f;
        EnsureSpace(6f);
        _page.Boxes.Add(new LayoutBox
        {
            Kind         = LayoutBoxKind.Rule,
            RuleX1       = _marginLeft,
            RuleY1       = ruleY,
            RuleX2       = _marginLeft + _contentWidth,
            RuleY2       = ruleY,
            RuleWidth    = 0.75f,
            RuleColorHex = "888888"
        });
        _y -= 6f;
        AddVerticalSpace(6f);
    }

    // ── Span with inline style ────────────────────────────────────────────────

    private void RenderSpan(HtmlNode node, string htmlDir)
    {
        string? style = node.Attrs.TryGetValue("style", out var s) ? s : null;
        if (style != null)
            PushInlineStyle(style);
        else
            PushStyle();  // no-op push

        RenderChildren(node, htmlDir);
        PopStyle();
    }

    // ── Pre / Code ────────────────────────────────────────────────────────────

    private void RenderPre(HtmlNode node, string htmlDir)
    {
        AddVerticalSpace(4f);
        bool saved = _inPre;
        _inPre = true;
        PushStyleExplicit(cur => cur with { FontFamily = "Courier New" });

        // Collect raw text from pre block
        var sb = new StringBuilder();
        CollectText(node, sb);
        string raw = sb.ToString().TrimEnd('\r', '\n');

        string pdfFont = FontMapper.Resolve("Courier New", false, false);
        float  fs      = CurrentStyle.FontSize;
        float  lh      = AfmMetrics.GetLineHeight(pdfFont, fs) * 1.2f;
        float  asc     = AfmMetrics.GetAscentPt(pdfFont, fs);

        string[] preLines = raw.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        foreach (string pl in preLines)
        {
            EnsureSpace(lh);
            _y -= asc;

            // Emit as single text run (truncate at content width)
            if (!string.IsNullOrEmpty(pl))
            {
                _page.Boxes.Add(new LayoutBox
                {
                    Kind       = LayoutBoxKind.TextRun,
                    Text       = pl,
                    FontName   = pdfFont,
                    FontSizePt = fs,
                    ColorHex   = CurrentStyle.ColorHex,
                    X          = _marginLeft,
                    Y          = _y,
                    Width      = AfmMetrics.MeasureString(pl, pdfFont, fs)
                });
            }
            _y -= lh - asc;
        }

        PopStyle();
        _inPre = saved;
        AddVerticalSpace(4f);
    }

    // ── Lists ─────────────────────────────────────────────────────────────────

    private void RenderListItem(HtmlNode node, string htmlDir)
    {
        // Determine bullet vs number
        // Heuristic: walk parent chain — if the immediate list container is ol, number it
        // We track _olCounter for ordered, use bullet for unordered
        float indent = _marginLeft + _listDepth * 18f;
        float fs     = CurrentStyle.FontSize;
        string font  = FontMapper.Resolve(CurrentStyle.FontFamily, CurrentStyle.Bold, CurrentStyle.Italic);
        float lh     = AfmMetrics.GetLineHeight(font, fs) * 1.2f;
        float asc    = AfmMetrics.GetAscentPt(font, fs);

        // Build bullet text — we approximate: use bullet for everything nested inside ul
        // The olCounter is managed by the ol handler.
        string bullet = "\u2022 ";  // default bullet
        // Try to detect if we're in an ordered list by checking if olCounter > 0
        // Since we increment olCounter only for ol nodes, if > 0 we're in ol.
        // But this is tricky with nesting; keep it simple.

        EnsureSpace(lh);
        _y -= asc;

        // Bullet box
        _page.Boxes.Add(new LayoutBox
        {
            Kind       = LayoutBoxKind.TextRun,
            Text       = bullet,
            FontName   = font,
            FontSizePt = fs,
            ColorHex   = CurrentStyle.ColorHex,
            X          = indent - 14f,
            Y          = _y,
            Width      = AfmMetrics.MeasureString(bullet, font, fs)
        });

        // Content of list item — treated as inline in the remaining width
        float savedLeft    = _marginLeft;
        float savedWidth   = _contentWidth;

        _y += asc; // rewind since InlineBuffer will re-advance
        var lineBuffer = new InlineBuffer(this, overrideLeft: indent, overrideWidth: _pageW - indent - _opts.MarginRightPt);
        CollectInline(node, htmlDir, lineBuffer);
        lineBuffer.Flush();
    }

    // ── Table ─────────────────────────────────────────────────────────────────

    private void RenderTable(HtmlNode node, string htmlDir)
    {
        AddVerticalSpace(6f);

        // Collect rows
        var rows = new List<List<HtmlNode>>();
        foreach (var child in FlattenTag(node, "tr"))
        {
            var cells = new List<HtmlNode>();
            foreach (var cell in child.Children)
                if (cell.Kind == HtmlNodeKind.Element &&
                    (cell.Name == "td" || cell.Name == "th"))
                    cells.Add(cell);
            if (cells.Count > 0)
                rows.Add(cells);
        }

        if (rows.Count == 0) return;

        int maxCols  = rows.Max(r => r.Count);
        if (maxCols == 0) return;
        float colW   = _contentWidth / maxCols;

        float fs     = CurrentStyle.FontSize;
        string font  = FontMapper.Resolve(CurrentStyle.FontFamily, false, false);
        float lh     = AfmMetrics.GetLineHeight(font, fs) * 1.2f;
        float cellPad = 3f;

        foreach (var row in rows)
        {
            // Estimate row height (single line for simplicity)
            float rowH = lh + cellPad * 2f;
            EnsureSpace(rowH);

            float cellX = _marginLeft;
            float rowTopY = _y;     // top of this row in PDF coords

            for (int ci = 0; ci < row.Count; ci++)
            {
                var cell    = row[ci];
                bool isHeader = cell.Name == "th";

                // Cell border
                _page.Boxes.Add(new LayoutBox
                {
                    Kind         = LayoutBoxKind.Rule,
                    RuleX1       = cellX,       RuleY1 = rowTopY,
                    RuleX2       = cellX + colW, RuleY2 = rowTopY,
                    RuleWidth    = 0.5f,
                    RuleColorHex = "AAAAAA"
                });
                _page.Boxes.Add(new LayoutBox
                {
                    Kind         = LayoutBoxKind.Rule,
                    RuleX1       = cellX,       RuleY1 = rowTopY - rowH,
                    RuleX2       = cellX + colW, RuleY2 = rowTopY - rowH,
                    RuleWidth    = 0.5f,
                    RuleColorHex = "AAAAAA"
                });
                _page.Boxes.Add(new LayoutBox
                {
                    Kind         = LayoutBoxKind.Rule,
                    RuleX1       = cellX, RuleY1 = rowTopY,
                    RuleX2       = cellX, RuleY2 = rowTopY - rowH,
                    RuleWidth    = 0.5f,
                    RuleColorHex = "AAAAAA"
                });
                _page.Boxes.Add(new LayoutBox
                {
                    Kind         = LayoutBoxKind.Rule,
                    RuleX1       = cellX + colW, RuleY1 = rowTopY,
                    RuleX2       = cellX + colW, RuleY2 = rowTopY - rowH,
                    RuleWidth    = 0.5f,
                    RuleColorHex = "AAAAAA"
                });

                // Text content
                var sb = new StringBuilder();
                CollectText(cell, sb);
                string cellText = sb.ToString().Trim();

                if (!string.IsNullOrEmpty(cellText))
                {
                    string cellFont = isHeader
                        ? FontMapper.Resolve(CurrentStyle.FontFamily, true, false)
                        : font;
                    float availW = colW - cellPad * 2f;
                    var lines = WordWrap(cellText, cellFont, fs, availW);
                    float lineY = rowTopY - cellPad - AfmMetrics.GetAscentPt(cellFont, fs);
                    foreach (var ln in lines)
                    {
                        if (!string.IsNullOrEmpty(ln))
                            _page.Boxes.Add(new LayoutBox
                            {
                                Kind       = LayoutBoxKind.TextRun,
                                Text       = ln,
                                FontName   = cellFont,
                                FontSizePt = fs,
                                ColorHex   = "000000",
                                X          = cellX + cellPad,
                                Y          = lineY,
                                Width      = AfmMetrics.MeasureString(ln, cellFont, fs)
                            });
                        lineY -= lh;
                    }
                }

                cellX += colW;
            }

            _y = rowTopY - rowH;
        }

        // Bottom border
        _page.Boxes.Add(new LayoutBox
        {
            Kind         = LayoutBoxKind.Rule,
            RuleX1       = _marginLeft,
            RuleY1       = _y,
            RuleX2       = _marginLeft + _contentWidth,
            RuleY2       = _y,
            RuleWidth    = 0.5f,
            RuleColorHex = "AAAAAA"
        });

        AddVerticalSpace(6f);
    }

    // ── Image ─────────────────────────────────────────────────────────────────

    private void RenderImg(HtmlNode node, string htmlDir)
    {
        if (!node.Attrs.TryGetValue("src", out string? src) || string.IsNullOrWhiteSpace(src))
            return;

        string imgPath = Path.IsPathRooted(src)
            ? src
            : Path.Combine(htmlDir, src.Replace('/', Path.DirectorySeparatorChar));

        if (!File.Exists(imgPath)) return;

        byte[] imgData;
        try { imgData = File.ReadAllBytes(imgPath); }
        catch { return; }

        var processed = ImageProcessor.Process(imgData);
        if (processed == null) return;

        string imgId  = $"htmlimg{_imgCounter}";
        string relId  = $"rId{100 + _imgCounter}";
        _imgCounter++;

        _doc.MediaById[imgId]    = imgData;
        _doc.MediaByRelId[relId] = imgId;

        // Scale to fit content width, keeping aspect ratio
        float maxW = _contentWidth;
        float maxH = _pageH - _marginTop - _marginBottom;

        float imgW = processed.Width;
        float imgH = processed.Height;
        float scale = Math.Min(maxW / imgW, maxH / imgH);
        if (scale > 1f) scale = 1f;

        float drawW = imgW * scale;
        float drawH = imgH * scale;

        AddVerticalSpace(4f);
        EnsureSpace(drawH + 4f);

        float imgX = _marginLeft + (_contentWidth - drawW) / 2f;
        float imgY = _y - drawH;

        _page.Boxes.Add(new LayoutBox
        {
            Kind      = LayoutBoxKind.Image,
            ImageRelId= relId,
            ImgX      = imgX,
            ImgY      = imgY,
            ImgW      = drawW,
            ImgH      = drawH
        });

        _y = imgY - 4f;
    }

    // ── Inline text emission ──────────────────────────────────────────────────

    private void EmitInlineText(string text)
    {
        if (_inPre) return; // handled separately
        // Normalise whitespace
        if (!_inPre)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        }
        if (string.IsNullOrEmpty(text)) return;
        // Delegate to current line buffer — but we don't have one here.
        // This method is only called when we're NOT inside a CollectInline context.
        // For top-level naked text, emit as a single-line block.
        var lb = new InlineBuffer(this);
        lb.AddText(text, CurrentStyle);
        lb.Flush();
    }

    private void EmitLineBreak()
    {
        InlineBuffer.ForceBreak(this);
    }

    // ── Inline collection (walk subtree, accumulate text spans) ──────────────

    private void CollectInline(HtmlNode node, string htmlDir, InlineBuffer buffer)
    {
        if (node.Kind == HtmlNodeKind.Text)
        {
            if (_inSkip) return;
            string t = _inPre ? node.Text
                               : System.Text.RegularExpressions.Regex.Replace(node.Text, @"\s+", " ");
            if (!string.IsNullOrEmpty(t))
                buffer.AddText(t, CurrentStyle);
            return;
        }

        switch (node.Name)
        {
            case "head": case "script": case "style": return;
            case "br":
                buffer.BreakLine();
                return;
            case "img":
                // Images inside inline content — emit as block
                buffer.Flush();
                RenderImg(node, htmlDir);
                return;
            case "b": case "strong":
                PushStyle(bold: true);
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            case "i": case "em":
                PushStyle(italic: true);
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            case "u":
                PushStyle(underline: true);
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            case "s": case "strike": case "del":
                PushStyle(strikethrough: true);
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            case "a":
                PushStyle(colorHex: "0000EE", underline: true, isLink: true);
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            case "span":
            {
                string? style = node.Attrs.TryGetValue("style", out var sv) ? sv : null;
                if (style != null) PushInlineStyle(style); else PushStyle();
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            }
            case "code":
                PushStyleExplicit(cur => cur with { FontFamily = "Courier New" });
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                PopStyle();
                return;
            default:
                foreach (var c in node.Children) CollectInline(c, htmlDir, buffer);
                return;
        }
    }

    // ── Style stack ───────────────────────────────────────────────────────────

    private InlineStyle CurrentStyle => _styleStack.Peek();

    private void PushStyle(
        bool?   bold          = null,
        bool?   italic        = null,
        bool?   underline     = null,
        bool?   strikethrough = null,
        string? colorHex      = null,
        bool?   isLink        = null)
    {
        var cur = CurrentStyle;
        _styleStack.Push(cur with
        {
            Bold          = bold          ?? cur.Bold,
            Italic        = italic        ?? cur.Italic,
            Underline     = underline     ?? cur.Underline,
            Strikethrough = strikethrough ?? cur.Strikethrough,
            ColorHex      = colorHex      ?? cur.ColorHex,
            IsLink        = isLink        ?? cur.IsLink
        });
    }

    private void PushStyleExplicit(Func<InlineStyle, InlineStyle> transform)
        => _styleStack.Push(transform(CurrentStyle));

    private void PopStyle()
    {
        if (_styleStack.Count > 1)
            _styleStack.Pop();
    }

    private void PushInlineStyle(string cssStyle)
    {
        var cur  = CurrentStyle;
        bool   bold          = cur.Bold;
        bool   italic        = cur.Italic;
        bool   underline     = cur.Underline;
        bool   strikethrough = cur.Strikethrough;
        string colorHex      = cur.ColorHex;
        string fontFamily    = cur.FontFamily;
        float  fontSize      = cur.FontSize;

        foreach (string decl in cssStyle.Split(';'))
        {
            int colon = decl.IndexOf(':');
            if (colon < 0) continue;
            string prop = decl.Substring(0, colon).Trim().ToLowerInvariant();
            string val  = decl.Substring(colon + 1).Trim();

            switch (prop)
            {
                case "color":
                    colorHex = ParseCssColor(val) ?? colorHex;
                    break;
                case "font-size":
                    fontSize = ParseCssFontSize(val, fontSize);
                    break;
                case "font-weight":
                    bold = val.Contains("bold", StringComparison.OrdinalIgnoreCase) ||
                           (int.TryParse(val, out int fw) && fw >= 700);
                    break;
                case "font-style":
                    italic = val.Contains("italic", StringComparison.OrdinalIgnoreCase) ||
                             val.Contains("oblique", StringComparison.OrdinalIgnoreCase);
                    break;
                case "font-family":
                    fontFamily = val.Trim('"', '\'').Split(',')[0].Trim();
                    break;
                case "text-decoration":
                    if (val.Contains("underline"))    underline     = true;
                    if (val.Contains("line-through")) strikethrough = true;
                    break;
            }
        }

        _styleStack.Push(new InlineStyle(fontFamily, fontSize, bold, italic,
                                          underline, strikethrough, colorHex, cur.IsLink));
    }

    // ── CSS helpers ───────────────────────────────────────────────────────────

    private static string? ParseCssColor(string val)
    {
        val = val.Trim();
        if (val.StartsWith('#'))
        {
            string hex = val.TrimStart('#');
            if (hex.Length == 3)
                hex = $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
            if (hex.Length == 6)
                return hex.ToUpperInvariant();
        }
        if (val.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase))
        {
            var parts = val.Substring(4).TrimEnd(')').Split(',');
            if (parts.Length >= 3 &&
                byte.TryParse(parts[0].Trim(), out byte r) &&
                byte.TryParse(parts[1].Trim(), out byte g) &&
                byte.TryParse(parts[2].Trim(), out byte b))
                return $"{r:X2}{g:X2}{b:X2}";
        }
        // Named colors (subset)
        return val.ToLowerInvariant() switch
        {
            "red"    => "FF0000",
            "green"  => "008000",
            "blue"   => "0000FF",
            "black"  => "000000",
            "white"  => "FFFFFF",
            "gray" or "grey" => "808080",
            "yellow" => "FFFF00",
            "orange" => "FFA500",
            "purple" => "800080",
            "navy"   => "000080",
            "teal"   => "008080",
            "maroon" => "800000",
            _        => null
        };
    }

    private static float ParseCssFontSize(string val, float current)
    {
        val = val.Trim();
        if (val.EndsWith("pt", StringComparison.OrdinalIgnoreCase) &&
            float.TryParse(val.Substring(0, val.Length - 2).Trim(),
                           System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out float pt))
            return pt;

        if (val.EndsWith("px", StringComparison.OrdinalIgnoreCase) &&
            float.TryParse(val.Substring(0, val.Length - 2).Trim(),
                           System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out float px))
            return px * 0.75f;

        if (val.EndsWith("em", StringComparison.OrdinalIgnoreCase) &&
            float.TryParse(val.Substring(0, val.Length - 2).Trim(),
                           System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out float em))
            return current * em;

        if (float.TryParse(val, System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out float bare))
            return bare;

        return current;
    }

    // ── Vertical spacing ──────────────────────────────────────────────────────

    private void AddVerticalSpace(float pts)
    {
        _y -= pts;
        if (_y < _marginBottom)
            StartNewPage();
    }

    // ── Utility ───────────────────────────────────────────────────────────────

    private static List<HtmlNode> FlattenTag(HtmlNode node, string tagName)
    {
        var result = new List<HtmlNode>();
        FlattenTagInner(node, tagName, result);
        return result;
    }

    private static void FlattenTagInner(HtmlNode node, string tagName, List<HtmlNode> result)
    {
        foreach (var child in node.Children)
        {
            if (child.Kind == HtmlNodeKind.Element && child.Name == tagName)
                result.Add(child);
            else
                FlattenTagInner(child, tagName, result);
        }
    }

    private static void CollectText(HtmlNode node, StringBuilder sb)
    {
        if (node.Kind == HtmlNodeKind.Text) { sb.Append(node.Text); return; }
        foreach (var child in node.Children) CollectText(child, sb);
    }

    private static List<string> WordWrap(string text, string font, float fontSize, float maxWidth)
    {
        var lines  = new List<string>();
        var words  = text.Split(' ');
        var current = new StringBuilder();
        float currentW  = 0f;
        float spaceW    = AfmMetrics.MeasureString(" ", font, fontSize);

        foreach (string word in words)
        {
            if (string.IsNullOrEmpty(word)) continue;
            float wordW = AfmMetrics.MeasureString(word, font, fontSize);
            if (current.Length == 0)
            {
                current.Append(word);
                currentW = wordW;
            }
            else
            {
                float needed = currentW + spaceW + wordW;
                if (needed <= maxWidth)
                {
                    current.Append(' ').Append(word);
                    currentW = needed;
                }
                else
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    current.Append(word);
                    currentW = wordW;
                }
            }
        }
        if (current.Length > 0) lines.Add(current.ToString());
        if (lines.Count == 0)   lines.Add(string.Empty);
        return lines;
    }

    private static Encoding DetectEncoding(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> bom = stackalloc byte[4];
        int read = fs.Read(bom);
        if (read >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) return Encoding.UTF8;
        if (read >= 2 && bom[0] == 0xFF && bom[1] == 0xFE) return Encoding.Unicode;
        if (read >= 2 && bom[0] == 0xFE && bom[1] == 0xFF) return Encoding.BigEndianUnicode;
        return Encoding.UTF8;
    }

    // ═════════════════════════════════════════════════════════════════════════
    // InlineBuffer: accumulates styled text fragments and word-wraps them
    // ═════════════════════════════════════════════════════════════════════════

    private sealed class InlineBuffer
    {
        private readonly HtmlConverter _conv;
        private readonly float         _left;
        private readonly float         _width;

        // Current line state
        private readonly List<(string text, InlineStyle style)> _line = new();
        private float _lineWidth;

        public InlineBuffer(HtmlConverter conv, float overrideLeft = -1, float overrideWidth = -1)
        {
            _conv  = conv;
            _left  = overrideLeft  >= 0 ? overrideLeft  : conv._marginLeft;
            _width = overrideWidth >= 0 ? overrideWidth : conv._contentWidth;
        }

        /// <summary>Force a line break from outside the buffer (e.g. &lt;br&gt;).</summary>
        public static void ForceBreak(HtmlConverter conv)
        {
            // We can't access the current buffer from outside, so just descend Y by one line.
            var style   = conv.CurrentStyle;
            string font = FontMapper.Resolve(style.FontFamily, style.Bold, style.Italic);
            float lh    = AfmMetrics.GetLineHeight(font, style.FontSize) * 1.2f;
            conv._y    -= lh;
            if (conv._y < conv._marginBottom)
                conv.StartNewPage();
        }

        public void BreakLine()
        {
            FlushLine();
        }

        public void AddText(string text, InlineStyle style)
        {
            // Split text into words, feeding them one by one
            string[] words   = text.Split(' ');
            bool firstWord   = true;

            foreach (string rawWord in words)
            {
                string word = rawWord;
                if (string.IsNullOrEmpty(word))
                {
                    if (!firstWord) AppendSpace(style);
                    firstWord = false;
                    continue;
                }

                string pdfFont = FontMapper.Resolve(style.FontFamily, style.Bold, style.Italic);
                float  spaceW  = AfmMetrics.MeasureString(" ", pdfFont, style.FontSize);
                float  wordW   = AfmMetrics.MeasureString(word, pdfFont, style.FontSize);

                if (_lineWidth + (_line.Count > 0 ? spaceW : 0) + wordW > _width && _line.Count > 0)
                {
                    FlushLine();
                    AppendWord(word, wordW, style);
                }
                else
                {
                    if (_line.Count > 0 && !firstWord)
                        AppendSpace(style);
                    AppendWord(word, wordW, style);
                }
                firstWord = false;
            }
        }

        private void AppendSpace(InlineStyle style)
        {
            string pdfFont = FontMapper.Resolve(style.FontFamily, style.Bold, style.Italic);
            float  spaceW  = AfmMetrics.MeasureString(" ", pdfFont, style.FontSize);
            _line.Add((" ", style));
            _lineWidth += spaceW;
        }

        private void AppendWord(string word, float wordW, InlineStyle style)
        {
            _line.Add((word, style));
            _lineWidth += wordW;
        }

        private void FlushLine()
        {
            if (_line.Count == 0) return;

            // Determine max font size in line for line height
            float maxFs  = _line.Max(f => f.style.FontSize);
            string refFont = FontMapper.Resolve(_line[0].style.FontFamily,
                                                 _line[0].style.Bold,
                                                 _line[0].style.Italic);
            float lh  = AfmMetrics.GetLineHeight(refFont, maxFs) * 1.2f;
            float asc = AfmMetrics.GetAscentPt(refFont, maxFs);

            _conv.EnsureSpace(lh);
            float baseline = _conv._y - asc;
            float x        = _left;

            foreach (var (txt, style) in _line)
            {
                if (string.IsNullOrEmpty(txt)) continue;
                string pdfFont = FontMapper.Resolve(style.FontFamily, style.Bold, style.Italic);
                float  w       = AfmMetrics.MeasureString(txt, pdfFont, style.FontSize);

                _conv._page.Boxes.Add(new LayoutBox
                {
                    Kind          = LayoutBoxKind.TextRun,
                    Text          = txt,
                    FontName      = pdfFont,
                    FontSizePt    = style.FontSize,
                    ColorHex      = style.ColorHex,
                    Underline     = style.Underline,
                    Strikethrough = style.Strikethrough,
                    X             = x,
                    Y             = baseline,
                    Width         = w
                });
                x += w;
            }

            _conv._y = baseline - (lh - asc);
            _line.Clear();
            _lineWidth = 0f;
        }

        public void Flush()
        {
            FlushLine();
        }
    }
}
