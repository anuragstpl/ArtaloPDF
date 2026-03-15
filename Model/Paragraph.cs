namespace ArtaloPDF.Model;

public sealed class Paragraph : IBodyElement
{
    public ParagraphProperties Properties { get; set; } = new();
    public List<Run>           Runs       { get; set; } = new();

    /// <summary>True if this paragraph contains only a single explicit page break.</summary>
    public bool IsPageBreak => Runs.Count == 1 && Runs[0].Kind == InlineKind.Break && Runs[0].BreakKind == BreakKind.Page;
}
