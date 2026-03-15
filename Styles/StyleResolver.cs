using ArtaloPDF.Model;

namespace ArtaloPDF.Styles;

/// <summary>
/// Resolves effective run/paragraph properties by walking the full style inheritance chain.
/// Effective property = direct formatting → character style → paragraph style chain → doc defaults → hardcoded defaults
/// </summary>
internal sealed class StyleResolver
{
    private readonly Document _doc;

    // Default hardcoded fallbacks (used when everything else is null)
    private static readonly RunProperties HardcodedRunDefaults = new()
    {
        FontFamily   = "Helvetica",
        FontSizePt   = 12f,
        Bold         = false,
        Italic       = false,
        Underline    = UnderlineStyle.None,
        ColorHex     = "000000",
        VerticalAlign= VerticalAlign.Baseline
    };

    private static readonly ParagraphProperties HardcodedParaDefaults = new()
    {
        Alignment      = TextAlignment.Left,
        SpaceBeforePt  = 0f,
        SpaceAfterPt   = 8f,   // Word default "Normal" style has 8pt after
        LineSpacingPt  = 1.08f, // "multiple" 1.08 is Word's default
        LineSpacingRule= LineSpacingRule.Auto,
        LineSpacingAuto= true
    };

    public StyleResolver(Document doc) => _doc = doc;

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>Resolve effective run properties for a run in context of its paragraph.</summary>
    public RunProperties ResolveRunProperties(Run run, Paragraph para)
    {
        // Build chain from lowest to highest priority:
        // 1. Hardcoded defaults
        // 2. Doc defaults
        // 3. Paragraph style chain (rPr)
        // 4. Character style chain (if run has rStyle)
        // 5. Paragraph-level rPr (para.Properties.RunProps)
        // 6. Run direct formatting

        var result = HardcodedRunDefaults.Clone();

        // Doc defaults
        if (_doc.DefaultRunProps is not null)
            result.MergeFrom(_doc.DefaultRunProps);

        // Paragraph style chain
        var paraStyleId = run.Properties.StyleId ?? para.Properties.StyleId;
        ApplyParagraphStyleRunChain(result, paraStyleId);

        // Character style
        if (run.Properties.StyleId is not null)
            ApplyCharacterStyleChain(result, run.Properties.StyleId);

        // Paragraph-level run properties
        if (para.Properties.RunProps is not null)
            result.MergeFrom(para.Properties.RunProps);

        // Direct run formatting
        result.MergeFrom(run.Properties);

        // Resolve theme colors
        ResolveThemeColor(result);

        // Resolve theme fonts
        ResolveThemeFont(result);

        return result;
    }

    /// <summary>Resolve effective paragraph properties for a paragraph.</summary>
    public ParagraphProperties ResolveParagraphProperties(Paragraph para)
    {
        var result = HardcodedParaDefaults.Clone();

        // Doc defaults
        if (_doc.DefaultParaProps is not null)
            result.MergeFrom(_doc.DefaultParaProps);

        // Style chain
        if (para.Properties.StyleId is not null)
            ApplyParagraphStyleChain(result, para.Properties.StyleId);

        // Direct formatting
        result.MergeFrom(para.Properties);

        return result;
    }

    // ── Style chain walkers ───────────────────────────────────────────────────

    /// <summary>Apply paragraph style chain's rPr onto a RunProperties (for default run props).</summary>
    private void ApplyParagraphStyleRunChain(RunProperties result, string? styleId)
    {
        if (styleId is null) return;

        // Walk chain from root to leaf, then apply in order (leaf overrides root)
        var chain = GetStyleChain(styleId, StyleType.Paragraph);
        foreach (var sd in chain)
            if (sd.RunProps is not null)
                result.MergeFrom(sd.RunProps);
    }

    private void ApplyCharacterStyleChain(RunProperties result, string? styleId)
    {
        if (styleId is null) return;

        // Try to find the character style; if not found, ignore
        var chain = GetStyleChain(styleId, StyleType.Character);
        foreach (var sd in chain)
            result.MergeFrom(sd.RunProps);
    }

    private void ApplyParagraphStyleChain(ParagraphProperties result, string? styleId)
    {
        if (styleId is null) return;

        var chain = GetStyleChain(styleId, StyleType.Paragraph);
        foreach (var sd in chain)
        {
            result.MergeFrom(sd.ParaProps);
            // Also apply rPr from para style chain into result.RunProps
            if (sd.RunProps is not null)
            {
                result.RunProps ??= new RunProperties();
                result.RunProps.MergeFrom(sd.RunProps);
            }
        }
    }

    /// <summary>Return style chain from root (basedOn ancestor) down to the given style.</summary>
    private List<StyleDefinition> GetStyleChain(string styleId, StyleType preferredType)
    {
        var chain  = new List<StyleDefinition>();
        var visited= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current= styleId;

        while (current is not null && !visited.Contains(current))
        {
            visited.Add(current);

            if (!_doc.Styles.TryGetValue(current, out var sd))
            {
                // Style not found — stop
                break;
            }

            chain.Insert(0, sd); // prepend so root comes first
            current = sd.BasedOn;
        }

        return chain;
    }

    // ── Theme resolution ──────────────────────────────────────────────────────

    private void ResolveThemeColor(RunProperties rp)
    {
        if (rp.ThemeColor is null) return;

        var resolved = ThemeReader.ResolveThemeColor(_doc, rp.ThemeColor, rp.ThemeTint, rp.ThemeShade);
        if (resolved is not null)
        {
            rp.ColorHex   = resolved;
            rp.ThemeColor = null;
        }
    }

    private void ResolveThemeFont(RunProperties rp)
    {
        // If font family looks like a theme font key, resolve it
        if (rp.FontFamilyAscii is not null && _doc.ThemeFonts.TryGetValue(rp.FontFamilyAscii, out var resolved))
            rp.FontFamilyAscii = resolved;

        // Update FontFamily from ascii variant
        rp.FontFamily ??= rp.FontFamilyAscii;
    }

    // ── Numbering ─────────────────────────────────────────────────────────────

    /// <summary>Get the effective NumberingLevel for a paragraph.</summary>
    public NumberingLevel? ResolveNumberingLevel(ParagraphProperties pp)
    {
        if (pp.NumId is null || pp.Ilvl is null) return null;
        int numId = pp.NumId.Value;
        int ilvl  = pp.Ilvl.Value;

        if (!_doc.ConcreteNumberings.TryGetValue(numId, out var concrete)) return null;
        if (!_doc.AbstractNumberings.TryGetValue(concrete.AbstractNumId, out var abstract_)) return null;

        // Check for level override
        if (concrete.Overrides.TryGetValue(ilvl, out var ov))
        {
            if (ov.OverrideLevel is not null) return ov.OverrideLevel;
        }

        abstract_.Levels.TryGetValue(ilvl, out var level);
        return level;
    }
}
