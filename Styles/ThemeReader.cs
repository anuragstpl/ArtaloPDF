using System.Xml.Linq;
using ArtaloPDF.Model;
using ArtaloPDF.Reader;

namespace ArtaloPDF.Styles;

/// <summary>Parses theme1.xml and populates Document.ThemeColors and ThemeFonts.</summary>
internal static class ThemeReader
{
    public static void ParseTheme(Document doc, byte[]? themeBytes)
    {
        if (themeBytes is null) return;
        using var ms   = new MemoryStream(themeBytes);
        XDocument xdoc;
        try { xdoc = XDocument.Load(ms); }
        catch { return; }

        var root = xdoc.Root;
        if (root is null) return;

        // Theme element names are in the 'a' namespace
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";

        // Color scheme
        var colorScheme = root.Descendants(a + "clrScheme").FirstOrDefault();
        if (colorScheme is not null)
        {
            foreach (var el in colorScheme.Elements())
            {
                var colorName = el.Name.LocalName; // dk1, lt1, dk2, lt2, accent1..accent6, hlink, folHlink
                var hex       = ExtractColorHex(el, a);
                if (hex is not null)
                    doc.ThemeColors[colorName] = hex;
            }
        }

        // Font scheme
        var fontScheme = root.Descendants(a + "fontScheme").FirstOrDefault();
        if (fontScheme is not null)
        {
            var majorFonts = fontScheme.Element(a + "majorFont");
            var minorFonts = fontScheme.Element(a + "minorFont");

            if (majorFonts is not null)
            {
                doc.ThemeFonts["majorHAnsi"] = majorFonts.Element(a + "latin")?.Attribute("typeface")?.Value ?? "Calibri Light";
                doc.ThemeFonts["majorBidi"]  = majorFonts.Element(a + "bidi") ?.Attribute("typeface")?.Value ?? "Calibri Light";
                doc.ThemeFonts["majorEastAsia"] = majorFonts.Element(a + "ea")?.Attribute("typeface")?.Value ?? "Calibri Light";
            }
            if (minorFonts is not null)
            {
                doc.ThemeFonts["minorHAnsi"] = minorFonts.Element(a + "latin")?.Attribute("typeface")?.Value ?? "Calibri";
                doc.ThemeFonts["minorBidi"]  = minorFonts.Element(a + "bidi") ?.Attribute("typeface")?.Value ?? "Calibri";
                doc.ThemeFonts["minorEastAsia"] = minorFonts.Element(a + "ea")?.Attribute("typeface")?.Value ?? "Calibri";
            }
        }
    }

    private static string? ExtractColorHex(XElement el, XNamespace a)
    {
        // Direct srgbClr
        var srgb = el.Element(a + "srgbClr");
        if (srgb is not null) return srgb.Attribute("val")?.Value;

        // System color (dk1=windowText, lt1=window)
        var sysClr = el.Element(a + "sysClr");
        if (sysClr is not null)
        {
            var lastClr = sysClr.Attribute("lastClr")?.Value;
            if (lastClr is not null) return lastClr;
        }

        return null;
    }

    /// <summary>Resolve a theme color name to a hex string using the document's color map.</summary>
    public static string? ResolveThemeColor(Document doc, string? themeColorName,
        string? themeTint = null, string? themeShade = null)
    {
        if (themeColorName is null) return null;

        if (!doc.ThemeColors.TryGetValue(themeColorName, out var hex))
        {
            // Fallback map for common names
            hex = themeColorName switch
            {
                "dk1"     or "dark1"    => "000000",
                "lt1"     or "light1"   => "FFFFFF",
                "dk2"     or "dark2"    => "44546A",
                "lt2"     or "light2"   => "E7E6E6",
                "accent1"               => "4472C4",
                "accent2"               => "ED7D31",
                "accent3"               => "A9D18E",
                "accent4"               => "FFC000",
                "accent5"               => "5B9BD5",
                "accent6"               => "70AD47",
                "hlink"                 => "0563C1",
                "folHlink"              => "954F72",
                _                       => null
            };
        }

        if (hex is null) return null;

        // Apply tint/shade (percentage adjustments)
        if (themeTint is not null && int.TryParse(themeTint, System.Globalization.NumberStyles.HexNumber, null, out int tint))
            hex = ApplyTint(hex, tint);
        else if (themeShade is not null && int.TryParse(themeShade, System.Globalization.NumberStyles.HexNumber, null, out int shade))
            hex = ApplyShade(hex, shade);

        return hex;
    }

    private static string ApplyTint(string hex, int tintVal)
    {
        // Tint: mix color with white. tintVal is 0-255 where 255=no change, 0=white
        if (!TryParseHex(hex, out int r, out int g, out int b)) return hex;
        float t = tintVal / 255f;
        r = (int)(255 - (255 - r) * t);
        g = (int)(255 - (255 - g) * t);
        b = (int)(255 - (255 - b) * t);
        return $"{r:X2}{g:X2}{b:X2}";
    }

    private static string ApplyShade(string hex, int shadeVal)
    {
        // Shade: mix color with black. shadeVal is 0-255 where 255=no change, 0=black
        if (!TryParseHex(hex, out int r, out int g, out int b)) return hex;
        float s = shadeVal / 255f;
        r = (int)(r * s);
        g = (int)(g * s);
        b = (int)(b * s);
        return $"{r:X2}{g:X2}{b:X2}";
    }

    private static bool TryParseHex(string hex, out int r, out int g, out int b)
    {
        r = g = b = 0;
        if (hex.Length != 6) return false;
        try
        {
            r = Convert.ToInt32(hex[0..2], 16);
            g = Convert.ToInt32(hex[2..4], 16);
            b = Convert.ToInt32(hex[4..6], 16);
            return true;
        }
        catch { return false; }
    }
}
