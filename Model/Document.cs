namespace ArtaloPDF.Model;

public interface IBodyElement { }

public sealed class SectionProperties
{
    // Page size in points (1pt = 1/72 inch; twips → / 20 → points)
    public float PageWidthPt   { get; set; } = 612f;   // Letter
    public float PageHeightPt  { get; set; } = 792f;
    // Margins in points
    public float MarginTopPt    { get; set; } = 72f;    // 1 inch default
    public float MarginBottomPt { get; set; } = 72f;
    public float MarginLeftPt   { get; set; } = 90f;    // 1.25 inch default
    public float MarginRightPt  { get; set; } = 90f;
    public float HeaderDistPt   { get; set; } = 35.4f;
    public float FooterDistPt   { get; set; } = 35.4f;
    public bool  LandscapeOrientation { get; set; }
    public int   Columns        { get; set; } = 1;
    public string? HeaderRelId  { get; set; }
    public string? FooterRelId  { get; set; }
    public string? FirstPageHeaderRelId { get; set; }
    public string? FirstPageFooterRelId { get; set; }
    public bool  DifferentFirstPage { get; set; }
}

public sealed class Document
{
    public List<IBodyElement>                  Body              { get; } = new();
    public SectionProperties                   Section           { get; set; } = new();
    public Dictionary<string, StyleDefinition> Styles            { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<int, AbstractNumbering>  AbstractNumberings{ get; } = new();
    public Dictionary<int, ConcreteNumbering>  ConcreteNumberings{ get; } = new();
    public Dictionary<string, byte[]>          MediaById         { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string>          MediaByRelId      { get; } = new(StringComparer.OrdinalIgnoreCase);
    // Image dimensions keyed by relId
    public Dictionary<string, (int W, int H)>  ImageDimensions   { get; } = new(StringComparer.OrdinalIgnoreCase);
    // Header/footer content
    public List<Paragraph>? DefaultHeader  { get; set; }
    public List<Paragraph>? DefaultFooter  { get; set; }
    public List<Paragraph>? FirstPageHeader{ get; set; }
    public List<Paragraph>? FirstPageFooter{ get; set; }
    // Default document run/para properties (from w:docDefaults)
    public RunProperties?           DefaultRunProps  { get; set; }
    public ParagraphProperties?     DefaultParaProps { get; set; }
    // Theme colors
    public Dictionary<string, string> ThemeColors    { get; } = new(StringComparer.OrdinalIgnoreCase);
    // Theme font mappings
    public Dictionary<string, string> ThemeFonts     { get; } = new(StringComparer.OrdinalIgnoreCase);
}
