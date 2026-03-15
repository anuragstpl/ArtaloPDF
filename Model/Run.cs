namespace ArtaloPDF.Model;

public enum InlineKind { Text, Break, Tab, Image, Field }

public sealed class Run
{
    public InlineKind    Kind        { get; set; } = InlineKind.Text;
    public string        Text        { get; set; } = string.Empty;
    public RunProperties Properties  { get; set; } = new();

    // For Break
    public BreakKind BreakKind { get; set; }

    // For Image
    public string? ImageRelId  { get; set; }
    public long    WidthEmu    { get; set; }
    public long    HeightEmu   { get; set; }

    // For Field
    public string? FieldType   { get; set; }   // "PAGE", "NUMPAGES", "DATE", etc.
    public string? FieldResult { get; set; }   // cached/fallback text
}
