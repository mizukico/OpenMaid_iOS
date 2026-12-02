using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace IosShell;

/// <summary>
/// The shell's one font decision: a Chinese font applied as the whole UI's default theme font, chosen by a fixed chain,
/// with the source named so the on-screen self-check can say which one is actually in use.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a theme and not per-label overrides.</b> Only the boot scene used to override its font; every other page and
/// every button built in code fell back to Godot's built-in font, which has no CJK glyphs — so on a device the whole
/// shell read as "no text at all". A default font on the theme covers labels, buttons, rich text and any node created
/// later, and <see cref="Install"/> also sets <c>ThemeDB.FallbackFont</c>, so even a control outside the page's tree
/// resolves to it.
/// </para>
/// <para>
/// <b>Why the bundled font wins.</b> The failing device build was the one whose only text used a
/// <c>SystemFont("PingFang SC")</c> override and was still blank, which is exactly the symptom of the system-font path
/// not delivering glyphs in that build. A font file in the bundle cannot fail that way, so the order is: a bundled
/// Chinese font (Noto Sans SC first), then the engine assembly's embedded Noto Sans JP, and only then the system font.
/// The system font remains the last resort rather than the first, and the self-check line reports which one answered.
/// </para>
/// <para>
/// The font files are not in the repository (the repo ships source only); the build injects them at
/// <c>res://Assets/fonts/</c>, and a user can drop one into <c>user://fonts/</c> with the Files app.
/// </para>
/// </remarks>
internal static class ShellTheme
{
    /// <summary>The UI font size used when a control does not override it.</summary>
    public const int DefaultFontSize = 20;

    /// <summary>Family names tried in order when no bundled font is available.</summary>
    public static readonly string[] SystemNames = ["PingFang SC", "Heiti SC", "Noto Sans CJK SC", "Noto Sans SC", "Sans-Serif"];

    /// <summary>Where a bundled font may sit, best (simplified Chinese, full coverage) first.</summary>
    private static readonly string[] BundledCandidates =
    [
        "res://Assets/fonts/NotoSansSC-Regular.otf",
        "res://Assets/fonts/NotoSansJP-Regular.otf",
        "res://Assets/NotoSansSC-Regular.otf",
        "user://fonts/NotoSansSC-Regular.otf",
        "user://fonts/NotoSansJP-Regular.otf",
    ];

    /// <summary>The characters the self-check asks a font for: Latin, digits and two common game hanzi.</summary>
    public const string GlyphProbe = "Aa09创的";

    private static Font? _font;
    private static string _source = "unresolved";

    /// <summary>The UI font: the resolved one, built once.</summary>
    public static Font Font => _font ??= Resolve();

    /// <summary>Where <see cref="Font"/> came from: a bundled path, the engine assembly, or the system.</summary>
    public static string Source => _source;

    /// <summary>Whether the UI font can draw the two probe hanzi — the fact the self-check reports.</summary>
    public static bool HasCjk => Font.HasChar('创') && Font.HasChar('的');

    /// <summary>The font's family name, or <c>?</c> when the platform reports none.</summary>
    public static string FamilyName
    {
        get
        {
            string name = Font.GetFontName();
            return string.IsNullOrWhiteSpace(name) ? "?" : name;
        }
    }

    /// <summary>
    /// Installs the font as the page's theme and as the tree-wide fallback, so every control on this page — and any
    /// control that later falls back — uses it. Idempotent.
    /// </summary>
    /// <param name="page">The page being shown.</param>
    public static void Install(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var theme = new Theme { DefaultFont = Font, DefaultFontSize = DefaultFontSize };
        page.Theme = theme;
        SceneTree? tree = page.GetTree();
        if (tree is not null)
        {
            tree.Root.Theme = theme;
        }

        ThemeDB.FallbackFont = Font;
        ThemeDB.FallbackFontSize = DefaultFontSize;
    }

    /// <summary>How many of <see cref="GlyphProbe"/>'s characters a font can draw.</summary>
    /// <param name="font">The font to ask.</param>
    /// <returns>The covered count and the probe's length.</returns>
    public static (int Covered, int Total) GlyphCount(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        int covered = 0;
        foreach (char ch in GlyphProbe)
        {
            if (font.HasChar(ch))
            {
                covered++;
            }
        }

        return (covered, GlyphProbe.Length);
    }

    private static Font Resolve()
    {
        foreach (string path in BundledCandidates)
        {
            Font? bundled = TryLoad(path);
            if (bundled is not null && bundled.HasChar('创'))
            {
                _source = path;
                return bundled;
            }
        }

        Font? embedded = TryEmbeddedEngineFont();
        if (embedded is not null && embedded.HasChar('创'))
        {
            _source = "OME.Assets.NotoSansJP-Regular.otf";
            return embedded;
        }

        var system = new SystemFont { FontNames = SystemNames, AllowSystemFallback = true };
        _source = system.HasChar('创') ? "system" : "system (no CJK)";
        return system;
    }

    private static Font? TryLoad(string path)
    {
        try
        {
            if (ResourceLoader.Exists(path))
            {
                Font? loaded = ResourceLoader.Load<Font>(path);
                if (loaded is not null)
                {
                    return loaded;
                }
            }

            // A raw file inside the package (the export's include_filter) or a real file (user://, a loose res:// in a
            // development run): read the bytes and hand them to a FontFile, which needs no import step.
            Godot.FileAccess? packed = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
            if (packed is not null)
            {
                byte[] bytes = packed.GetBuffer((long)packed.GetLength());
                packed.Close();
                return new FontFile { Data = bytes };
            }

            string global = ProjectSettings.GlobalizePath(path);
            if (File.Exists(global))
            {
                return new FontFile { Data = File.ReadAllBytes(global) };
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            GD.PushWarning($"[font] {path}: {error.GetType().Name}: {error.Message}");
        }

        return null;
    }

    /// <summary>
    /// The engine project embeds a Noto Sans JP (4,533,028 B) for its own options panel; the shell reuses it when the
    /// build injected no Chinese font of its own. Only present in the game stage, where the shell is compiled into OME.
    /// </summary>
    private static Font? TryEmbeddedEngineFont()
    {
        foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!string.Equals(assembly.GetName().Name, "OME", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                using Stream? stream = assembly.GetManifestResourceStream("OME.Assets.NotoSansJP-Regular.otf");
                if (stream is null)
                {
                    return null;
                }

                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return new FontFile { Data = buffer.ToArray() };
            }
            catch (Exception error) when (error is IOException or NotSupportedException)
            {
                GD.PushWarning($"[font] embedded Noto: {error.GetType().Name}: {error.Message}");
            }
        }

        return null;
    }

    /// <summary>Every candidate the resolution tries, for a log line or a report.</summary>
    public static IReadOnlyList<string> Candidates => BundledCandidates;
}
