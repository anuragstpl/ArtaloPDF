using ArtaloPDF.Model;

namespace ArtaloPDF.Styles;

/// <summary>Tracks list counters and generates list label strings.</summary>
internal sealed class NumberingResolver
{
    private readonly Document _doc;
    // (numId, ilvl) → current counter value
    private readonly Dictionary<(int, int), int> _counters = new();
    // (numId, ilvl) → start value (for restart detection)
    private readonly Dictionary<(int, int), int> _startValues = new();

    public NumberingResolver(Document doc) => _doc = doc;

    /// <summary>Returns the label text for a list item and advances the counter.</summary>
    public string GetLabel(int numId, int ilvl)
    {
        var level = ResolveLevel(numId, ilvl);
        if (level is null) return "";

        if (level.Format == NumberFormat.Bullet)
        {
            // Bullet — return the bullet character; no counter
            return level.BulletChar ?? "\u2022";
        }

        // Advance counter
        int counter = GetCounter(numId, ilvl, level.StartAt);
        _counters[(numId, ilvl)] = counter + 1;

        // Reset subordinate levels
        ResetSubordinateLevels(numId, ilvl);

        // Format the level text pattern (e.g., "%1." or "%1.%2.")
        return FormatLevelText(level.LevelText, numId, ilvl, counter, level.Format);
    }

    private string FormatLevelText(string template, int numId, int ilvl, int counter, NumberFormat format)
    {
        if (string.IsNullOrEmpty(template)) return FormatNumber(counter, format);

        var result = template;
        for (int lvl = ilvl; lvl >= 0; lvl--)
        {
            var placeholder = $"%{lvl + 1}";
            if (!result.Contains(placeholder)) continue;

            var lvlDef = ResolveLevel(numId, lvl);
            if (lvlDef is null) continue;

            int c = lvl == ilvl ? counter : GetCounter(numId, lvl, lvlDef.StartAt) - 1;
            if (c < 1) c = 1;
            result = result.Replace(placeholder, FormatNumber(c, lvlDef.Format));
        }
        return result;
    }

    private static string FormatNumber(int n, NumberFormat fmt) => fmt switch
    {
        NumberFormat.Decimal      => n.ToString(),
        NumberFormat.DecimalZero  => n.ToString("00"),
        NumberFormat.LowerLetter  => ToLetter(n, false),
        NumberFormat.UpperLetter  => ToLetter(n, true),
        NumberFormat.LowerRoman   => ToRoman(n, false),
        NumberFormat.UpperRoman   => ToRoman(n, true),
        NumberFormat.Ordinal      => ToOrdinal(n),
        NumberFormat.CardinalText => n.ToString(), // simplified
        _                         => n.ToString()
    };

    private static string ToLetter(int n, bool upper)
    {
        if (n <= 0) n = 1;
        string letters = "";
        while (n > 0)
        {
            n--;
            letters = (char)('a' + n % 26) + letters;
            n /= 26;
        }
        return upper ? letters.ToUpperInvariant() : letters;
    }

    private static string ToRoman(int n, bool upper)
    {
        if (n <= 0) return n.ToString();
        var numerals = new (int v, string s)[]
        {
            (1000,"m"),(900,"cm"),(500,"d"),(400,"cd"),
            (100,"c"), (90,"xc"), (50,"l"), (40,"xl"),
            (10,"x"),  (9,"ix"),  (5,"v"),  (4,"iv"),(1,"i")
        };
        string result = "";
        foreach (var (v, s) in numerals)
            while (n >= v) { result += s; n -= v; }
        return upper ? result.ToUpperInvariant() : result;
    }

    private static string ToOrdinal(int n)
    {
        string suffix = (n % 100) switch { 11 or 12 or 13 => "th", _ => (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" } };
        return n + suffix;
    }

    private int GetCounter(int numId, int ilvl, int startAt)
    {
        var key = (numId, ilvl);
        if (!_counters.TryGetValue(key, out int counter))
        {
            // Check for startOverride
            if (_doc.ConcreteNumberings.TryGetValue(numId, out var concrete)
             && concrete.Overrides.TryGetValue(ilvl, out var ov)
             && ov.StartAt.HasValue)
                counter = ov.StartAt.Value;
            else
                counter = startAt;
            _counters[key] = counter;
        }
        return counter;
    }

    private void ResetSubordinateLevels(int numId, int ilvl)
    {
        // When a level is incremented, reset all deeper levels
        for (int subLvl = ilvl + 1; subLvl <= 8; subLvl++)
        {
            var key = (numId, subLvl);
            if (_counters.ContainsKey(key))
            {
                var level = ResolveLevel(numId, subLvl);
                _counters[key] = level?.StartAt ?? 1;
            }
        }
    }

    private NumberingLevel? ResolveLevel(int numId, int ilvl)
    {
        if (!_doc.ConcreteNumberings.TryGetValue(numId, out var concrete)) return null;

        // Check for level override with full level definition
        if (concrete.Overrides.TryGetValue(ilvl, out var ov) && ov.OverrideLevel is not null)
            return ov.OverrideLevel;

        if (!_doc.AbstractNumberings.TryGetValue(concrete.AbstractNumId, out var abs)) return null;
        abs.Levels.TryGetValue(ilvl, out var level);
        return level;
    }
}
