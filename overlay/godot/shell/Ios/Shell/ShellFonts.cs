using Godot;

namespace IosShell;

/// <summary>The one UI font stack the diagnostic pages share: system Chinese font first, nothing bundled.</summary>
internal static class ShellFonts
{
    /// <summary>Family names tried in order; the first one the platform has is used.</summary>
    public static readonly string[] Names = ["PingFang SC", "Noto Sans SC", "Noto Sans CJK SC", "Noto Sans JP"];

    /// <summary>A system font with the project's fallback order.</summary>
    public static SystemFont Create() => new() { FontNames = Names, AllowSystemFallback = true };

    /// <summary>The family name actually resolved, for page headers.</summary>
    public static string Describe(Font font)
    {
        string name = font.GetFontName();
        return string.IsNullOrWhiteSpace(name) ? "系统默认字体" : name;
    }
}
