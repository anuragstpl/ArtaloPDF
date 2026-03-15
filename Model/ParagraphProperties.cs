namespace ArtaloPDF.Model;

public sealed class TabStop
{
    public float        PositionPt { get; set; }
    public TabAlignment Alignment  { get; set; }
    public char         LeaderChar { get; set; } = ' ';
}

public sealed class ParagraphBorder
{
    public BorderStyle TopStyle    { get; set; }
    public BorderStyle BottomStyle { get; set; }
    public BorderStyle LeftStyle   { get; set; }
    public BorderStyle RightStyle  { get; set; }
    public float       TopWidthPt  { get; set; }
    public float       BottomWidthPt{ get; set; }
    public float       LeftWidthPt { get; set; }
    public float       RightWidthPt{ get; set; }
    public string?     TopColorHex { get; set; }
    public string?     BottomColorHex{ get; set; }
    public string?     LeftColorHex{ get; set; }
    public string?     RightColorHex{ get; set; }
}

public sealed class Shading
{
    public string? FillHex       { get; set; }
    public string? ColorHex      { get; set; }
    public string? Pattern       { get; set; }  // "clear", "solid", etc.
    public string? ThemeColor    { get; set; }
    public string? ThemeFill     { get; set; }
}

public sealed class ParagraphProperties
{
    public string?          StyleId             { get; set; }
    public TextAlignment    Alignment           { get; set; } = TextAlignment.Left;
    public float?           SpaceBeforePt       { get; set; }
    public float?           SpaceAfterPt        { get; set; }
    public float?           LineSpacingPt       { get; set; }
    public LineSpacingRule  LineSpacingRule     { get; set; } = LineSpacingRule.Auto;
    public bool             LineSpacingAuto     { get; set; } = true;
    public float?           IndentLeftPt        { get; set; }
    public float?           IndentRightPt       { get; set; }
    public float?           IndentFirstLinePt   { get; set; }  // positive=indent, negative=hanging
    public int?             NumId               { get; set; }
    public int?             Ilvl                { get; set; }
    public bool             PageBreakBefore     { get; set; }
    public bool             KeepWithNext        { get; set; }
    public bool             KeepLines           { get; set; }
    public bool             SuppressAutoHyphens { get; set; }
    public bool             ContextualSpacing   { get; set; }
    public ParagraphBorder? Borders             { get; set; }
    public Shading?         Shading             { get; set; }
    public List<TabStop>    TabStops            { get; set; } = new();
    public RunProperties?   RunProps            { get; set; }  // paragraph-level rPr
    public string?          OutlineLevel        { get; set; }  // "0"-"8" for headings

    public ParagraphProperties Clone()
    {
        var c = (ParagraphProperties)MemberwiseClone();
        c.TabStops = new List<TabStop>(TabStops);
        c.RunProps = RunProps?.Clone();
        return c;
    }

    public void MergeFrom(ParagraphProperties over)
    {
        if (over.StyleId           != null) StyleId           = over.StyleId;
        if (over.SpaceBeforePt     != null) SpaceBeforePt     = over.SpaceBeforePt;
        if (over.SpaceAfterPt      != null) SpaceAfterPt      = over.SpaceAfterPt;
        if (over.LineSpacingPt     != null) { LineSpacingPt = over.LineSpacingPt; LineSpacingRule = over.LineSpacingRule; LineSpacingAuto = over.LineSpacingAuto; }
        if (over.IndentLeftPt      != null) IndentLeftPt      = over.IndentLeftPt;
        if (over.IndentRightPt     != null) IndentRightPt     = over.IndentRightPt;
        if (over.IndentFirstLinePt != null) IndentFirstLinePt = over.IndentFirstLinePt;
        if (over.NumId             != null) { NumId = over.NumId; Ilvl = over.Ilvl; }
        if (over.Borders           != null) Borders           = over.Borders;
        if (over.Shading           != null) Shading           = over.Shading;
        if (over.TabStops.Count    > 0)     TabStops          = new List<TabStop>(over.TabStops);
        if (over.RunProps          != null) { RunProps ??= new RunProperties(); RunProps.MergeFrom(over.RunProps); }
        // bool flags: only override if explicitly set (we treat true as set, false is default)
        if (over.PageBreakBefore)  PageBreakBefore  = true;
        if (over.KeepWithNext)     KeepWithNext     = true;
        if (over.KeepLines)        KeepLines        = true;
        if (over.ContextualSpacing)ContextualSpacing= true;
        // alignment is always overridden
        Alignment = over.Alignment;
        if (over.OutlineLevel != null) OutlineLevel = over.OutlineLevel;
    }
}
