using System;
using Godot;

namespace IosShell;

/// <summary>The one UI font stack the diagnostic pages share: whatever <see cref="ShellTheme"/> resolved, nothing bundled here.</summary>
internal static class ShellFonts
{
    /// <summary>Family names tried in order when no bundled font is available (the same list the theme uses).</summary>
    public static readonly string[] Names = ShellTheme.SystemNames;

    /// <summary>
    /// The font the UI actually uses — the same object the theme installed, so the coverage page measures what the player
    /// reads rather than a second font that might resolve differently.
    /// </summary>
    public static Font Create() => ShellTheme.Font;

    /// <summary>The family name actually resolved, for page headers.</summary>
    public static string Describe(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        string name = font.GetFontName();
        return string.IsNullOrWhiteSpace(name) ? "系统默认字体" : name;
    }
}
