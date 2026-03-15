using ArtaloPDF.Model;

namespace ArtaloPDF.Layout;

public enum LayoutBoxKind { TextRun, Rule, Image, Shading }

/// <summary>A positioned, renderable unit on a page.</summary>
public sealed class LayoutBox
{
    public LayoutBoxKind Kind { get; set; }

    // ── TextRun ───────────────────────────────────────────────────────────────
    public string      Text        { get; set; } = string.Empty;
    public string      FontName    { get; set; } = "Helvetica";  // PDF standard font name
    public float       FontSizePt  { get; set; } = 12f;
    public string      ColorHex    { get; set; } = "000000";
    public string?     BgColorHex  { get; set; }   // highlight/shading
    public bool        Underline   { get; set; }
    public bool        Strikethrough{ get; set; }
    public float       CharSpacingPt{ get; set; }  // extra tracking

    // ── Position (PDF coordinate system: origin bottom-left, Y up) ───────────
    public float X { get; set; }
    public float Y { get; set; }   // baseline Y
    public float Width { get; set; }

    // ── Rule (border/line) ────────────────────────────────────────────────────
    public float RuleX1     { get; set; }
    public float RuleY1     { get; set; }
    public float RuleX2     { get; set; }
    public float RuleY2     { get; set; }
    public float RuleWidth  { get; set; }
    public string RuleColorHex { get; set; } = "000000";

    // ── Shading rectangle ─────────────────────────────────────────────────────
    public float ShadingX   { get; set; }
    public float ShadingY   { get; set; }
    public float ShadingW   { get; set; }
    public float ShadingH   { get; set; }

    // ── Image ─────────────────────────────────────────────────────────────────
    public string? ImageRelId { get; set; }
    public float   ImgX      { get; set; }
    public float   ImgY      { get; set; }
    public float   ImgW      { get; set; }
    public float   ImgH      { get; set; }
}
