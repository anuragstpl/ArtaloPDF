namespace ArtaloPDF.Model;

public enum TextAlignment  { Left, Center, Right, Justify, Distribute }
public enum LineSpacingRule{ Auto, Exact, AtLeast }
public enum BreakKind      { Line, Page, Column }
public enum TabAlignment   { Left, Center, Right, Decimal, Bar }
public enum StyleType      { Paragraph, Character, Table, Numbering, Default }
public enum NumberFormat
{
    Decimal, LowerLetter, UpperLetter, LowerRoman, UpperRoman,
    Bullet, None, Ordinal, CardinalText, DecimalZero
}
public enum UnderlineStyle { None, Single, Double, Thick, Dotted, Dash, Wave }
public enum VerticalAlign  { Baseline, Superscript, Subscript }
public enum TableWidthUnit { Auto, Dxa, Pct, Nil }
public enum BorderStyle    { None, Single, Thick, Double, Dotted, Dashed, DotDash }
public enum HeaderFooterType { Default, First, Even }
