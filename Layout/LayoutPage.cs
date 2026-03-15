namespace ArtaloPDF.Layout;

/// <summary>A fully laid-out page ready for PDF rendering.</summary>
public sealed class LayoutPage
{
    public int           PageNumber { get; set; }
    public float         Width      { get; set; }
    public float         Height     { get; set; }
    public List<LayoutBox> Boxes    { get; } = new();
}
