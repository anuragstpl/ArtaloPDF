namespace ArtaloPDF.Fonts;

public static class StandardFonts
{
    public const string Helvetica             = "Helvetica";
    public const string HelveticaBold         = "Helvetica-Bold";
    public const string HelveticaOblique      = "Helvetica-Oblique";
    public const string HelveticaBoldOblique  = "Helvetica-BoldOblique";
    public const string TimesRoman            = "Times-Roman";
    public const string TimesBold             = "Times-Bold";
    public const string TimesItalic           = "Times-Italic";
    public const string TimesBoldItalic       = "Times-BoldItalic";
    public const string Courier               = "Courier";
    public const string CourierBold           = "Courier-Bold";
    public const string CourierOblique        = "Courier-Oblique";
    public const string CourierBoldOblique    = "Courier-BoldOblique";
    public const string Symbol                = "Symbol";
    public const string ZapfDingbats          = "ZapfDingbats";

    public static readonly string[] All =
    [
        Helvetica, HelveticaBold, HelveticaOblique, HelveticaBoldOblique,
        TimesRoman, TimesBold, TimesItalic, TimesBoldItalic,
        Courier, CourierBold, CourierOblique, CourierBoldOblique,
        Symbol, ZapfDingbats
    ];

    public static string Select(string baseName, bool bold, bool italic) => baseName switch
    {
        "Helvetica" => (bold, italic) switch
        {
            (true, true)  => HelveticaBoldOblique,
            (true, false) => HelveticaBold,
            (false, true) => HelveticaOblique,
            _             => Helvetica
        },
        "Times-Roman" => (bold, italic) switch
        {
            (true, true)  => TimesBoldItalic,
            (true, false) => TimesBold,
            (false, true) => TimesItalic,
            _             => TimesRoman
        },
        "Courier" => (bold, italic) switch
        {
            (true, true)  => CourierBoldOblique,
            (true, false) => CourierBold,
            (false, true) => CourierOblique,
            _             => Courier
        },
        _ => Helvetica // fallback
    };
}
