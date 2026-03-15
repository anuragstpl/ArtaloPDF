namespace ArtaloPDF.Model;

public sealed class RunProperties
{
    public string?        FontFamily        { get; set; }
    public string?        FontFamilyAscii   { get; set; }  // w:ascii
    public string?        FontFamilyEastAsia{ get; set; }  // w:eastAsia
    public float?         FontSizePt        { get; set; }  // half-points → /2
    public bool?          Bold              { get; set; }
    public bool?          Italic            { get; set; }
    public UnderlineStyle? Underline        { get; set; }
    public bool?          Strikethrough     { get; set; }
    public bool?          DoubleStrikethrough { get; set; }
    public VerticalAlign? VerticalAlign     { get; set; }
    public string?        ColorHex          { get; set; }  // "RRGGBB" or "auto"
    public string?        HighlightColor    { get; set; }  // Word named color
    public string?        ShadingFillHex    { get; set; }
    public float?         CharSpacingPt     { get; set; }  // w:spacing / 20
    public float?         KerningPt         { get; set; }
    public string?        StyleId           { get; set; }  // w:rStyle
    public bool?          Caps              { get; set; }
    public bool?          SmallCaps         { get; set; }
    public bool?          Hidden            { get; set; }
    public string?        ThemeColor        { get; set; }  // theme color name before resolution
    public string?        ThemeTint         { get; set; }
    public string?        ThemeShade        { get; set; }

    /// <summary>Deep clone for style inheritance merging.</summary>
    public RunProperties Clone() => (RunProperties)MemberwiseClone();

    /// <summary>Apply overrides from <paramref name="over"/> onto this (null = don't override).</summary>
    public void MergeFrom(RunProperties over)
    {
        if (over.FontFamily         != null) FontFamily          = over.FontFamily;
        if (over.FontFamilyAscii    != null) FontFamilyAscii     = over.FontFamilyAscii;
        if (over.FontFamilyEastAsia != null) FontFamilyEastAsia  = over.FontFamilyEastAsia;
        if (over.FontSizePt         != null) FontSizePt          = over.FontSizePt;
        if (over.Bold               != null) Bold                = over.Bold;
        if (over.Italic             != null) Italic              = over.Italic;
        if (over.Underline          != null) Underline           = over.Underline;
        if (over.Strikethrough      != null) Strikethrough       = over.Strikethrough;
        if (over.DoubleStrikethrough!= null) DoubleStrikethrough = over.DoubleStrikethrough;
        if (over.VerticalAlign      != null) VerticalAlign       = over.VerticalAlign;
        if (over.ColorHex           != null) ColorHex            = over.ColorHex;
        if (over.HighlightColor     != null) HighlightColor      = over.HighlightColor;
        if (over.ShadingFillHex     != null) ShadingFillHex      = over.ShadingFillHex;
        if (over.CharSpacingPt      != null) CharSpacingPt       = over.CharSpacingPt;
        if (over.KerningPt          != null) KerningPt           = over.KerningPt;
        if (over.StyleId            != null) StyleId             = over.StyleId;
        if (over.Caps               != null) Caps                = over.Caps;
        if (over.SmallCaps          != null) SmallCaps           = over.SmallCaps;
        if (over.Hidden             != null) Hidden              = over.Hidden;
        if (over.ThemeColor         != null) ThemeColor          = over.ThemeColor;
        if (over.ThemeTint          != null) ThemeTint           = over.ThemeTint;
        if (over.ThemeShade         != null) ThemeShade          = over.ThemeShade;
    }
}
