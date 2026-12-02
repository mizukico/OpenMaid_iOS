namespace Ome.Platform.Ios;

/// <summary>Where the UI font came from, in the order the port prefers them.</summary>
public enum FontSource
{
    /// <summary>No candidate was usable; the caller still has to draw with something.</summary>
    None,

    /// <summary>A font file the build put in the package (or the user dropped in <c>user://fonts/</c>).</summary>
    Bundled,

    /// <summary>The engine assembly's embedded Noto Sans JP (game stage only).</summary>
    Embedded,

    /// <summary>The platform's own system font.</summary>
    System,
}

/// <summary>Which font answered, whether it can draw the probe hanzi, and the token a self-check line prints.</summary>
/// <param name="Source">Bundled, Embedded or System — never <see cref="FontSource.None"/> for a real decision.</param>
/// <param name="HasCjk">Whether the chosen font can draw the probe hanzi.</param>
/// <param name="Detail">The <c>src=</c> value, e.g. <c>system (no CJK)</c>.</param>
public readonly record struct FontChoice(FontSource Source, bool HasCjk, string Detail);

/// <summary>
/// The font fallback order of the iOS shell, as a pure decision: a bundled file first, the engine's embedded font second,
/// the system font last — and the system font is always available as an object, so "no font at all" is a property of the
/// choice (<see cref="FontChoice.HasCjk"/> false), never a missing return value.
/// </summary>
/// <remarks>
/// This is the rule that must not throw and must not come back empty: the shell's whole UI depends on getting a font
/// object back even when the package carries no font file. Keeping the decision here (no Godot type) lets a desktop test
/// exercise every combination, including the one the device hit: package without <c>fonts</c>, system font that cannot
/// resolve a hanzi.
/// </remarks>
public static class FontSourcePolicy
{
    /// <summary>The source order used when a candidate exists.</summary>
    public static readonly IReadOnlyList<FontSource> Order = [FontSource.Bundled, FontSource.Embedded, FontSource.System];

    /// <summary>Chooses the font source from what was actually found.</summary>
    /// <param name="bundledUsable">A bundled font file exists and can draw the probe hanzi.</param>
    /// <param name="embeddedUsable">The engine assembly's embedded font exists and can draw the probe hanzi.</param>
    /// <param name="systemHasCjk">The system font can draw the probe hanzi.</param>
    /// <returns>The choice; <see cref="FontSource.None"/> is never returned.</returns>
    public static FontChoice Decide(bool bundledUsable, bool embeddedUsable, bool systemHasCjk)
    {
        if (bundledUsable)
        {
            return new FontChoice(FontSource.Bundled, true, "bundled");
        }

        if (embeddedUsable)
        {
            return new FontChoice(FontSource.Embedded, true, "embedded");
        }

        return new FontChoice(FontSource.System, systemHasCjk, systemHasCjk ? "system" : "system (no CJK)");
    }
}
