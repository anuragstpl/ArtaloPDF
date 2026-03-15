namespace ArtaloPDF.Model;

public sealed class StyleDefinition
{
    public string               Id           { get; set; } = string.Empty;
    public string               Name         { get; set; } = string.Empty;
    public StyleType            Type         { get; set; }
    public string?              BasedOn      { get; set; }
    public string?              LinkedStyle  { get; set; }
    public string?              NextStyle    { get; set; }
    public bool                 IsDefault    { get; set; }
    public RunProperties        RunProps     { get; set; } = new();
    public ParagraphProperties  ParaProps    { get; set; } = new();
}
