using ArtaloPDF.Fonts;
using ArtaloPDF.Model;

namespace ArtaloPDF.Layout;

/// <summary>Breaks a list of resolved (text, font, size) fragments into lines that fit a given width.</summary>
internal static class LineBreaker
{
    public sealed class Fragment
    {
        public string  Text        { get; set; } = string.Empty;
        public string  FontName    { get; set; } = "Helvetica";
        public float   FontSizePt  { get; set; } = 12f;
        public string  ColorHex    { get; set; } = "000000";
        public string? BgColorHex  { get; set; }
        public bool    Underline   { get; set; }
        public bool    Strikethrough { get; set; }
        public float   CharSpacingPt { get; set; }
        public bool    IsSpace     { get; set; }   // this fragment is a space (breakpoint)
        public bool    IsTab       { get; set; }
        public bool    IsLineBreak { get; set; }
        public bool    IsPageBreak { get; set; }
        public bool    IsImage     { get; set; }
        public string? ImageRelId  { get; set; }
        public float   ImageWidthPt{ get; set; }
        public float   ImageHeightPt{ get; set; }
        public float   Width       { get; set; }   // pre-measured
    }

    public sealed class Line
    {
        public List<Fragment> Fragments { get; } = new();
        public bool IsPageBreak { get; set; }
        public bool IsForcedLineBreak { get; set; }
        public float TotalWidth  => Fragments.Sum(f => f.Width);
        public float MaxAscent   { get; set; }
        public float MaxDescent  { get; set; }   // positive = below baseline
        public float LineHeight  { get; set; }
    }

    /// <summary>Break resolved fragments into lines that fit <paramref name="availableWidth"/>.</summary>
    public static List<Line> BreakIntoLines(IEnumerable<Fragment> allFragments, float availableWidth)
    {
        var lines    = new List<Line>();
        var current  = new Line();
        float curW   = 0f;

        foreach (var frag in allFragments)
        {
            // Hard page break
            if (frag.IsPageBreak)
            {
                if (current.Fragments.Count > 0) { FinalizeLineHeight(current); lines.Add(current); }
                var breakLine = new Line { IsPageBreak = true };
                lines.Add(breakLine);
                current = new Line();
                curW = 0f;
                continue;
            }

            // Forced line break (\n)
            if (frag.IsLineBreak)
            {
                current.IsForcedLineBreak = true;
                FinalizeLineHeight(current);
                lines.Add(current);
                current = new Line();
                curW = 0f;
                continue;
            }

            // Image
            if (frag.IsImage)
            {
                if (curW + frag.Width > availableWidth && current.Fragments.Count > 0)
                {
                    FinalizeLineHeight(current);
                    lines.Add(current);
                    current = new Line();
                    curW = 0f;
                }
                current.Fragments.Add(frag);
                curW += frag.Width;
                UpdateLineMetrics(current, frag);
                continue;
            }

            // Tab: advance to next tab stop (simplified: advance by 0.5 inch)
            if (frag.IsTab)
            {
                current.Fragments.Add(frag);
                curW += frag.Width;
                continue;
            }

            // Normal text fragment
            if (frag.IsSpace)
            {
                // Trailing spaces don't cause wrap
                current.Fragments.Add(frag);
                curW += frag.Width;
                UpdateLineMetrics(current, frag);
                continue;
            }

            // Word fragment — check if it fits
            if (curW + frag.Width > availableWidth && current.Fragments.Count > 0)
            {
                // Remove trailing spaces from current line
                while (current.Fragments.Count > 0 && current.Fragments[^1].IsSpace)
                    current.Fragments.RemoveAt(current.Fragments.Count - 1);

                FinalizeLineHeight(current);
                lines.Add(current);
                current = new Line();
                curW = 0f;
            }

            // If the word itself is wider than the available width, force-break it
            if (frag.Width > availableWidth && string.IsNullOrEmpty(frag.Text) == false)
            {
                var split = SplitFitFragment(frag, availableWidth);
                foreach (var part in split)
                {
                    if (current.Fragments.Count > 0 && part.Width + curW > availableWidth)
                    {
                        FinalizeLineHeight(current);
                        lines.Add(current);
                        current = new Line();
                        curW = 0f;
                    }
                    current.Fragments.Add(part);
                    curW += part.Width;
                    UpdateLineMetrics(current, part);
                }
                continue;
            }

            current.Fragments.Add(frag);
            curW += frag.Width;
            UpdateLineMetrics(current, frag);
        }

        // Last line
        while (current.Fragments.Count > 0 && current.Fragments[^1].IsSpace)
            current.Fragments.RemoveAt(current.Fragments.Count - 1);
        if (current.Fragments.Count > 0)
        {
            FinalizeLineHeight(current);
            lines.Add(current);
        }

        return lines;
    }

    private static void UpdateLineMetrics(Line line, Fragment frag)
    {
        if (frag.IsImage)
        {
            line.MaxAscent  = Math.Max(line.MaxAscent, frag.ImageHeightPt);
            return;
        }
        float asc  = AfmMetrics.GetAscentPt(frag.FontName, frag.FontSizePt);
        float desc = -AfmMetrics.GetDescentPt(frag.FontName, frag.FontSizePt); // make positive
        line.MaxAscent  = Math.Max(line.MaxAscent, asc);
        line.MaxDescent = Math.Max(line.MaxDescent, desc);
    }

    private static void FinalizeLineHeight(Line line)
    {
        if (line.MaxAscent == 0f && line.Fragments.Count == 0)
        {
            line.MaxAscent = 12f * 718f / 1000f;
            line.MaxDescent= 12f * 207f / 1000f;
        }
        line.LineHeight = line.MaxAscent + line.MaxDescent;
    }

    /// <summary>Force-split a fragment character by character to fit availableWidth.</summary>
    private static List<Fragment> SplitFitFragment(Fragment frag, float maxW)
    {
        var parts = new List<Fragment>();
        var current = "";
        float curW  = 0f;

        foreach (char c in frag.Text)
        {
            float cw = AfmMetrics.MeasureChar(c, frag.FontName, frag.FontSizePt);
            if (curW + cw > maxW && current.Length > 0)
            {
                parts.Add(Clone(frag, current, curW));
                current = c.ToString();
                curW    = cw;
            }
            else
            {
                current += c;
                curW    += cw;
            }
        }
        if (current.Length > 0)
            parts.Add(Clone(frag, current, curW));

        return parts;
    }

    private static Fragment Clone(Fragment src, string text, float width) => new()
    {
        Text       = text,
        FontName   = src.FontName,
        FontSizePt = src.FontSizePt,
        ColorHex   = src.ColorHex,
        BgColorHex = src.BgColorHex,
        Underline  = src.Underline,
        Strikethrough = src.Strikethrough,
        CharSpacingPt = src.CharSpacingPt,
        Width      = width
    };

    /// <summary>Convert paragraph runs into a flat list of fragments (words + spaces + breaks).</summary>
    public static IEnumerable<Fragment> RunsToFragments(
        IEnumerable<(string text, string fontName, float size, string colorHex,
                     string? bgColor, bool underline, bool strike, float spacing,
                     bool isTab, bool isLineBreak, bool isPageBreak,
                     bool isImage, string? imageRelId, float imageW, float imageH)> runs,
        float tabWidth)
    {
        foreach (var run in runs)
        {
            if (run.isPageBreak)
            {
                yield return new Fragment { IsPageBreak = true };
                continue;
            }
            if (run.isLineBreak)
            {
                yield return new Fragment { IsLineBreak = true, FontName = run.fontName, FontSizePt = run.size };
                continue;
            }
            if (run.isTab)
            {
                yield return new Fragment { IsTab = true, Width = tabWidth, FontName = run.fontName, FontSizePt = run.size };
                continue;
            }
            if (run.isImage)
            {
                yield return new Fragment
                {
                    IsImage      = true,
                    ImageRelId   = run.imageRelId,
                    ImageWidthPt = run.imageW,
                    ImageHeightPt= run.imageH,
                    Width        = run.imageW
                };
                continue;
            }

            // Split text into words and spaces
            var text = run.text;
            int i = 0;
            while (i < text.Length)
            {
                // Collect space run
                int spaceStart = i;
                while (i < text.Length && text[i] == ' ') i++;
                if (i > spaceStart)
                {
                    var spaces = text[spaceStart..i];
                    float spW  = AfmMetrics.MeasureString(spaces, run.fontName, run.size);
                    yield return new Fragment
                    {
                        Text = spaces, FontName = run.fontName, FontSizePt = run.size,
                        ColorHex = run.colorHex, BgColorHex = run.bgColor,
                        Underline = run.underline, Strikethrough = run.strike,
                        CharSpacingPt = run.spacing, IsSpace = true, Width = spW
                    };
                }
                if (i >= text.Length) break;

                // Collect word
                int wordStart = i;
                while (i < text.Length && text[i] != ' ') i++;
                if (i > wordStart)
                {
                    var word = text[wordStart..i];
                    float wW = AfmMetrics.MeasureString(word, run.fontName, run.size);
                    yield return new Fragment
                    {
                        Text = word, FontName = run.fontName, FontSizePt = run.size,
                        ColorHex = run.colorHex, BgColorHex = run.bgColor,
                        Underline = run.underline, Strikethrough = run.strike,
                        CharSpacingPt = run.spacing, Width = wW
                    };
                }
            }
        }
    }
}
