using System.Text;
using ArtaloPDF.Fonts;
using ArtaloPDF.Layout;

namespace ArtaloPDF.Pdf;

/// <summary>
/// Builds a PDF page content stream from LayoutBoxes.
/// Tracks the current graphics state to minimize redundant PDF operators.
/// </summary>
internal sealed class PdfContentStream
{
    private readonly StringBuilder _sb = new();
    private string? _currentFont;
    private float   _currentFontSize;
    private string  _currentColor = "0 0 0";
    private bool    _inTextBlock;

    // Font resource name → PDF standard font name (populated by PdfWriter)
    public Dictionary<string, string> FontResources { get; } = new();

    // Image resource name → relId
    public Dictionary<string, string> ImageResources { get; } = new();

    public void BeginPage()
    {
        _sb.Append("q\n");
        _currentFont     = null;
        _currentFontSize = 0f;
        _currentColor    = "";
        _inTextBlock     = false;
    }

    public void EndPage() => _sb.Append("Q\n");

    /// <summary>Emit all boxes for a page.</summary>
    public void EmitBoxes(IEnumerable<LayoutBox> boxes, float pageHeight)
    {
        foreach (var box in boxes)
        {
            switch (box.Kind)
            {
                case LayoutBoxKind.TextRun:
                    EmitTextRun(box, pageHeight);
                    break;
                case LayoutBoxKind.Rule:
                    EmitRule(box, pageHeight);
                    break;
                case LayoutBoxKind.Image:
                    EmitImage(box, pageHeight);
                    break;
                case LayoutBoxKind.Shading:
                    EmitShading(box, pageHeight);
                    break;
            }
        }
        EndTextBlock();
    }

    private void EmitTextRun(LayoutBox box, float pageHeight)
    {
        if (string.IsNullOrEmpty(box.Text)) return;

        // Get or register font resource
        string fontResName = GetFontResName(box.FontName);

        // Flush rule/image mode → enter text mode
        EndTextBlock();
        BeginTextBlock();

        // Set font if changed
        if (_currentFont != fontResName || Math.Abs(_currentFontSize - box.FontSizePt) > 0.001f)
        {
            _sb.Append($"/{fontResName} {PdfStreamWriter.FormatFloat(box.FontSizePt)} Tf\n");
            _currentFont     = fontResName;
            _currentFontSize = box.FontSizePt;
        }

        // Set color if changed
        string color = HexToRgb(box.ColorHex);
        if (color != _currentColor)
        {
            _sb.Append($"{color} rg\n");
            _currentColor = color;
        }

        // Character spacing
        if (box.CharSpacingPt != 0f)
            _sb.Append($"{PdfStreamWriter.FormatFloat(box.CharSpacingPt)} Tc\n");

        // Position: PDF Y origin is bottom-left, Y increases upward
        // box.Y is the baseline Y in our layout (which descends from top)
        // We already store Y as PDF-coordinate-system (Y-up from bottom)
        float pdfX = box.X;
        float pdfY = box.Y;  // already in PDF coords (computed by LayoutEngine)

        _sb.Append($"{PdfStreamWriter.FormatFloat(pdfX)} {PdfStreamWriter.FormatFloat(pdfY)} Td\n");

        // Show text using literal string
        _sb.Append("(");
        AppendEscapedText(box.Text);
        _sb.Append(") Tj\n");

        // Reset character spacing
        if (box.CharSpacingPt != 0f)
            _sb.Append("0 Tc\n");

        // Reset Td (so next text box positions absolutely)
        // We use BT/ET per text run for simplicity (avoids cumulative Td)
        EndTextBlock();
    }

    private void EmitRule(LayoutBox box, float pageHeight)
    {
        EndTextBlock();
        string color = HexToRgb(box.RuleColorHex);
        _sb.Append($"{PdfStreamWriter.FormatFloat(box.RuleWidth)} w\n");
        _sb.Append($"{color} RG\n");
        _sb.Append($"{PdfStreamWriter.FormatFloat(box.RuleX1)} {PdfStreamWriter.FormatFloat(box.RuleY1)} m\n");
        _sb.Append($"{PdfStreamWriter.FormatFloat(box.RuleX2)} {PdfStreamWriter.FormatFloat(box.RuleY2)} l\n");
        _sb.Append("S\n");
    }

    private void EmitImage(LayoutBox box, float pageHeight)
    {
        if (box.ImageRelId is null) return;
        EndTextBlock();

        string imgResName = GetImageResName(box.ImageRelId);
        float  w = box.ImgW, h = box.ImgH;
        float  x = box.ImgX, y = box.ImgY;

        // PDF image transform: [w 0 0 h x y] cm
        _sb.Append("q\n");
        _sb.Append($"{PdfStreamWriter.FormatFloat(w)} 0 0 {PdfStreamWriter.FormatFloat(h)} " +
                   $"{PdfStreamWriter.FormatFloat(x)} {PdfStreamWriter.FormatFloat(y)} cm\n");
        _sb.Append($"/{imgResName} Do\n");
        _sb.Append("Q\n");
    }

    private void EmitShading(LayoutBox box, float pageHeight)
    {
        if (box.BgColorHex is null) return;
        EndTextBlock();

        string color = HexToRgb(box.BgColorHex);
        _sb.Append($"{color} rg\n");
        _sb.Append($"{PdfStreamWriter.FormatFloat(box.ShadingX)} {PdfStreamWriter.FormatFloat(box.ShadingY)} " +
                   $"{PdfStreamWriter.FormatFloat(box.ShadingW)} {PdfStreamWriter.FormatFloat(box.ShadingH)} re f\n");
        // Reset fill color to black
        _currentColor = "";
    }

    private void BeginTextBlock()
    {
        if (!_inTextBlock)
        {
            _sb.Append("BT\n");
            _inTextBlock = true;
        }
    }

    private void EndTextBlock()
    {
        if (_inTextBlock)
        {
            _sb.Append("ET\n");
            _inTextBlock = false;
            _currentFont = null; // font must be re-set in new BT block
        }
    }

    private void AppendEscapedText(string text)
    {
        var bytes = AfmMetrics.EncodeWinAnsi(text);
        foreach (byte b in bytes)
        {
            switch (b)
            {
                case (byte)'\\': _sb.Append("\\\\"); break;
                case (byte)'(':  _sb.Append("\\("); break;
                case (byte)')':  _sb.Append("\\)"); break;
                case 13:         _sb.Append("\\r"); break;
                default:
                    if (b < 32 || b > 126)
                        _sb.Append($"\\{Convert.ToString(b, 8).PadLeft(3, '0')}"); // octal escape
                    else
                        _sb.Append((char)b);
                    break;
            }
        }
    }

    private string GetFontResName(string pdfFontName)
    {
        foreach (var kv in FontResources)
            if (kv.Value == pdfFontName) return kv.Key;

        string name = $"F{FontResources.Count + 1}";
        FontResources[name] = pdfFontName;
        return name;
    }

    private string GetImageResName(string relId)
    {
        foreach (var kv in ImageResources)
            if (kv.Value == relId) return kv.Key;

        string name = $"Im{ImageResources.Count + 1}";
        ImageResources[name] = relId;
        return name;
    }

    private static string HexToRgb(string? hex)
    {
        if (hex is null || hex == "auto" || hex.Length < 6) return "0 0 0";
        try
        {
            int r = Convert.ToInt32(hex[0..2], 16);
            int g = Convert.ToInt32(hex[2..4], 16);
            int b = Convert.ToInt32(hex[4..6], 16);
            string rf = PdfStreamWriter.FormatFloat(r / 255f);
            string gf = PdfStreamWriter.FormatFloat(g / 255f);
            string bf = PdfStreamWriter.FormatFloat(b / 255f);
            return $"{rf} {gf} {bf}";
        }
        catch { return "0 0 0"; }
    }

    public byte[] ToBytes() => Encoding.Latin1.GetBytes(_sb.ToString());
}
