namespace ArtaloPDF.Fonts;

/// <summary>Maps Word/Windows font names to standard PDF font base names.</summary>
internal static class FontMapper
{
    private static readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase)
    {
        // Helvetica family
        ["Arial"]                   = "Helvetica",
        ["Arial Narrow"]            = "Helvetica",
        ["Arial Black"]             = "Helvetica",
        ["Helvetica"]               = "Helvetica",
        ["Helvetica Neue"]          = "Helvetica",
        ["Calibri"]                 = "Helvetica",
        ["Calibri Light"]           = "Helvetica",
        ["Carlito"]                 = "Helvetica",
        ["Verdana"]                 = "Helvetica",
        ["Tahoma"]                  = "Helvetica",
        ["Trebuchet MS"]            = "Helvetica",
        ["Geneva"]                  = "Helvetica",
        ["Gill Sans"]               = "Helvetica",
        ["Optima"]                  = "Helvetica",
        ["Futura"]                  = "Helvetica",
        ["Franklin Gothic Medium"]  = "Helvetica",
        ["Century Gothic"]          = "Helvetica",
        ["Myriad Pro"]              = "Helvetica",
        ["Segoe UI"]                = "Helvetica",
        ["Segoe UI Light"]          = "Helvetica",
        ["Impact"]                  = "Helvetica",
        ["Candara"]                 = "Helvetica",
        ["Corbel"]                  = "Helvetica",
        ["Comic Sans MS"]           = "Helvetica",

        // Times family
        ["Times New Roman"]         = "Times-Roman",
        ["Times"]                   = "Times-Roman",
        ["Times Roman"]             = "Times-Roman",
        ["Georgia"]                 = "Times-Roman",
        ["Garamond"]                = "Times-Roman",
        ["Palatino"]                = "Times-Roman",
        ["Palatino Linotype"]       = "Times-Roman",
        ["Book Antiqua"]            = "Times-Roman",
        ["Century"]                 = "Times-Roman",
        ["Century Schoolbook"]      = "Times-Roman",
        ["Cambria"]                 = "Times-Roman",
        ["Constantia"]              = "Times-Roman",
        ["Bookman Old Style"]       = "Times-Roman",
        ["Caslon"]                  = "Times-Roman",
        ["Minion Pro"]              = "Times-Roman",
        ["Baskerville"]             = "Times-Roman",

        // Courier family (monospace)
        ["Courier New"]             = "Courier",
        ["Courier"]                 = "Courier",
        ["Lucida Console"]          = "Courier",
        ["Lucida Sans Typewriter"]  = "Courier",
        ["Consolas"]                = "Courier",
        ["Monaco"]                  = "Courier",
        ["Menlo"]                   = "Courier",
        ["Source Code Pro"]         = "Courier",
        ["Inconsolata"]             = "Courier",
        ["Andale Mono"]             = "Courier",
        ["DejaVu Sans Mono"]        = "Courier",
        ["Fira Mono"]               = "Courier",
        ["Ubuntu Mono"]             = "Courier",

        // Symbol
        ["Symbol"]                  = "Symbol",
        ["Wingdings"]               = "ZapfDingbats",
        ["Wingdings 2"]             = "ZapfDingbats",
        ["Wingdings 3"]             = "ZapfDingbats",
        ["Webdings"]                = "ZapfDingbats",
        ["Marlett"]                 = "ZapfDingbats",
    };

    /// <summary>Get the PDF standard font base name for a Word font name.</summary>
    public static string GetPdfBaseName(string? fontFamily)
    {
        if (string.IsNullOrWhiteSpace(fontFamily)) return "Helvetica";
        if (_map.TryGetValue(fontFamily, out var pdf)) return pdf;

        // Heuristic: contains "mono" or "courier" → Courier; contains "serif" variants
        var lower = fontFamily.ToLowerInvariant();
        if (lower.Contains("mono") || lower.Contains("console") || lower.Contains("courier"))
            return "Courier";
        if (lower.Contains("roman") || lower.Contains("serif") || lower.Contains("georgia"))
            return "Times-Roman";

        return "Helvetica"; // default
    }

    /// <summary>Resolve full standard PDF font name given Word font + bold + italic.</summary>
    public static string Resolve(string? fontFamily, bool bold, bool italic)
    {
        var baseName = GetPdfBaseName(fontFamily);
        return StandardFonts.Select(baseName, bold, italic);
    }
}
