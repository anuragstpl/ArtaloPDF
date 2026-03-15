using System.Xml.Linq;

namespace ArtaloPDF.Reader;

/// <summary>All OOXML namespace constants used throughout parsing.</summary>
internal static class NS
{
    public static readonly XNamespace W   = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public static readonly XNamespace R   = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static readonly XNamespace A   = "http://schemas.openxmlformats.org/drawingml/2006/main";
    public static readonly XNamespace WP  = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    public static readonly XNamespace MC  = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    public static readonly XNamespace V   = "urn:schemas-microsoft-com:vml";
    public static readonly XNamespace O   = "urn:schemas-microsoft-com:office:office";
    public static readonly XNamespace W10 = "urn:schemas-microsoft-com:office:word";
    public static readonly XNamespace PIC = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    public static readonly XNamespace CP  = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    public static readonly XNamespace DC  = "http://purl.org/dc/elements/1.1/";
    public static readonly XNamespace THM = "http://schemas.openxmlformats.org/drawingml/2006/themeOverride";
    public static readonly XNamespace THM1= "http://schemas.openxmlformats.org/drawingml/2006/theme";
    public static readonly XNamespace W14 = "http://schemas.microsoft.com/office/word/2010/wordml";
    public static readonly XNamespace W15 = "http://schemas.microsoft.com/office/word/2012/wordml";

    // Relationship types
    public const string RT_OFFICE_DOC  = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    public const string RT_STYLES      = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
    public const string RT_NUMBERING   = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering";
    public const string RT_THEME       = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme";
    public const string RT_IMAGE       = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image";
    public const string RT_HYPERLINK   = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";
    public const string RT_HEADER      = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/header";
    public const string RT_FOOTER      = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer";
    public const string RT_FOOTNOTES   = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes";
    public const string RT_ENDNOTES    = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/endnotes";
}
