namespace ArtaloPDF.Model;

public sealed class TableProperties
{
    public float?        WidthPt        { get; set; }
    public TableWidthUnit WidthUnit     { get; set; } = TableWidthUnit.Auto;
    public float?        CellSpacingPt  { get; set; }
    public float         LeftIndentPt   { get; set; }
    public string?       AlignmentStr   { get; set; }
    public TableBorders? Borders        { get; set; }
    public Shading?      Shading        { get; set; }
    public bool          Layout         { get; set; }  // false=auto, true=fixed
}

public sealed class TableBorders
{
    public TableBorderLine? Top    { get; set; }
    public TableBorderLine? Bottom { get; set; }
    public TableBorderLine? Left   { get; set; }
    public TableBorderLine? Right  { get; set; }
    public TableBorderLine? InsideH{ get; set; }
    public TableBorderLine? InsideV{ get; set; }
}

public sealed class TableBorderLine
{
    public BorderStyle Style    { get; set; }
    public float       WidthPt  { get; set; }
    public string?     ColorHex { get; set; }
}

public sealed class TableCellProperties
{
    public float?        WidthPt        { get; set; }
    public TableWidthUnit WidthUnit     { get; set; } = TableWidthUnit.Dxa;
    public int           GridSpan       { get; set; } = 1;
    public bool          VMergeStart    { get; set; }
    public bool          VMergeContinue { get; set; }
    public Shading?      Shading        { get; set; }
    public TableBorders? Borders        { get; set; }
    public float         PaddingTopPt   { get; set; } = 2.88f;
    public float         PaddingBottomPt{ get; set; } = 2.88f;
    public float         PaddingLeftPt  { get; set; } = 5.76f;
    public float         PaddingRightPt { get; set; } = 5.76f;
    public TextAlignment VerticalAlign  { get; set; } = TextAlignment.Left;  // top/center/bottom
    public bool          NoWrap         { get; set; }
}

public sealed class TableCell
{
    public TableCellProperties Properties { get; set; } = new();
    public List<IBodyElement>  Content    { get; set; } = new();
}

public sealed class TableRow
{
    public List<TableCell> Cells         { get; set; } = new();
    public float?          HeightPt      { get; set; }
    public bool            HeightExact   { get; set; }
    public bool            IsHeader      { get; set; }
    public bool            CantSplit     { get; set; }
}

public sealed class Table : IBodyElement
{
    public TableProperties  Properties { get; set; } = new();
    public List<TableRow>   Rows       { get; set; } = new();
    // Column widths in twips (resolved from w:tblGrid)
    public List<float>      GridColWidthsPt { get; set; } = new();
}
