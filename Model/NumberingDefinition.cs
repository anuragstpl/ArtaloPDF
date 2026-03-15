namespace ArtaloPDF.Model;

public sealed class NumberingLevel
{
    public int          Ilvl             { get; set; }
    public NumberFormat Format           { get; set; }
    public string       LevelText        { get; set; } = "%1.";
    public TextAlignment Alignment       { get; set; } = TextAlignment.Left;
    public float        IndentLeftPt     { get; set; }
    public float        IndentHangingPt  { get; set; }
    public float        TabStopPt        { get; set; }
    public string?      BulletChar       { get; set; }  // Unicode bullet char
    public string?      BulletFontFamily { get; set; }
    public RunProperties RunProps        { get; set; } = new();
    public int          StartAt          { get; set; } = 1;
    public bool         IsLegal          { get; set; }
    public bool         TentativeOverride{ get; set; }
}

public sealed class AbstractNumbering
{
    public int                    AbstractNumId { get; set; }
    public Dictionary<int, NumberingLevel> Levels { get; } = new();
    public string?                NumStyleLink  { get; set; }
    public string?                StyleLink     { get; set; }
}

public sealed class ConcreteNumbering
{
    public int  NumId          { get; set; }
    public int  AbstractNumId  { get; set; }
    // Level overrides: ilvl → override
    public Dictionary<int, NumberingLevelOverride> Overrides { get; } = new();
}

public sealed class NumberingLevelOverride
{
    public int  Ilvl     { get; set; }
    public int? StartAt  { get; set; }
    public NumberingLevel? OverrideLevel { get; set; }
}
