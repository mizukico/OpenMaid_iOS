using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Ome.Platform.Ios;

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
/// The decision itself lives in <see cref="FontSourcePolicy"/>, which a desktop test can exercise without Godot.
/// </para>
/// <para>
/// <b>Nothing here may throw, and nothing may create a font that cannot load.</b> A package with no font files, a broken
/// font file and an unreadable <c>user://</c> are all ordinary states: each is caught, logged and answered with the next
/// candidate, and the last answer is the engine's own default font. No <see cref="SystemFont"/> is ever constructed: it
/// resolves its family lazily, and a family the platform names but cannot load makes FreeType log
/// <c>Error loading font: ''</c> — the exact line that failed the v0.3.0 headless gate.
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
        // The single package puts the font beside the executable as well as in the pack: the exporter
        // does not always pack a runtime-loaded file into the .pck, and on iOS the bundle path is a
        // real file the OS can open. Try the pack first, then the bundle.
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
    private static bool? _hasCjk;
    private static bool _usingEngineDefault;
    private static Font? _systemFont;
    private static string _systemFamily = string.Empty;
    private static bool _systemProbeDone;

    /// <summary>The UI font; never null, never throws — the system font is the last candidate.</summary>
    public static Font Font
    {
        get
        {
            if (_font is not null)
            {
                return _font;
            }

            try
            {
                _font = Resolve();
            }
            catch (Exception error)
            {
                Warn($"resolve failed: {error.GetType().Name}: {error.Message}");
                _source = "none (engine default)";
                _hasCjk = false;
                _usingEngineDefault = true;
                _font = EngineDefaultFont();
            }

            return _font;
        }
    }

    /// <summary>Where <see cref="Font"/> came from: a bundled path, the engine assembly, or the system.</summary>
    public static string Source => _source;

    /// <summary>Whether the UI theme was actually applied (false when the font could not even draw Latin).</summary>
    public static bool Installed { get; private set; }

    /// <summary>Whether the UI font can draw the two probe hanzi — the fact the self-check reports.</summary>
    public static bool HasCjk
    {
        get
        {
            if (_hasCjk is { } known)
            {
                return known;
            }

            bool value = SafeHasCjk(Font);
            _hasCjk = value;
            return value;
        }
    }

    /// <summary>The font's family name, or <c>?</c> when the platform reports none.</summary>
    public static string FamilyName
    {
        get
        {
            try
            {
                string name = Font.GetFontName();
                return string.IsNullOrWhiteSpace(name) ? "?" : name;
            }
            catch (Exception)
            {
                return "?";
            }
        }
    }

    /// <summary>
    /// Installs the font as the page's theme and as the tree-wide fallback, so every control on this page — and any
    /// control that later falls back — uses it. Idempotent and never throws: a theme that cannot be installed leaves the
    /// engine's default theme, which still draws Latin text and the shell's own style boxes.
    /// </summary>
    /// <param name="page">The page being shown.</param>
    public static void Install(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        try
        {
            Font font = Font;
            // The engine's own default is already in place: installing it as the theme would be a no-op, and replacing
            // ThemeDB.FallbackFont with the value it already holds is pointless. Report it and leave the theme alone.
            if (_usingEngineDefault)
            {
                Installed = false;
                return;
            }

            // A font that cannot even draw Latin must not replace a working default: an unresolved font as the global
            // fallback would blank the engine's own theme too (buttons, tooltips), which is exactly the "black screen, no
            // borders" a device reports. Keep the engine default and let the self-check say so.
            bool usable = SafeCanDraw(font, 'A') && SafeCanDraw(font, '0');
            if (!usable)
            {
                Warn("font draws no Latin; keeping the engine default theme");
                Installed = false;
                return;
            }

            var theme = new Theme { DefaultFont = font, DefaultFontSize = DefaultFontSize };
            page.Theme = theme;
            SceneTree? tree = page.GetTree();
            if (tree is not null)
            {
                tree.Root.Theme = theme;
            }

            ThemeDB.FallbackFont = font;
            ThemeDB.FallbackFontSize = DefaultFontSize;
            Installed = true;
        }
        catch (Exception error)
        {
            Warn($"theme install failed: {error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>How many of <see cref="GlyphProbe"/>'s characters a font can draw; a font that throws counts as none.</summary>
    /// <param name="font">The font to ask.</param>
    /// <returns>The covered count and the probe's length.</returns>
    public static (int Covered, int Total) GlyphCount(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        int covered = 0;
        foreach (char ch in GlyphProbe)
        {
            try
            {
                if (font.HasChar(ch))
                {
                    covered++;
                }
            }
            catch (Exception)
            {
                // One unanswerable character is "no glyph", not a reason to fail the page.
            }
        }

        return (covered, GlyphProbe.Length);
    }

    private static Font Resolve()
    {
        // A smoke switch, not a product path: on a development host the system font always resolves a hanzi, so the
        // device's "no CJK anywhere" state can only be exercised by deciding it. No SystemFont is created here — the
        // engine's own default carries the Latin glyphs.
        if (HasArgument("--font-none"))
        {
            _source = "none (simulated by --font-none)";
            _hasCjk = false;
            _usingEngineDefault = true;
            return EngineDefaultFont();
        }

        Font? bundled = FindBundled(out string bundledSource);
        Font? embedded = bundled is null ? TryEmbeddedEngineFont() : null;
        // Only asked for when nothing better exists, and only built when the platform names a real font file: a
        // SystemFont whose family does not resolve makes FreeType log "Error loading font: ''" the moment a glyph is
        // asked for, which the headless gate (correctly) counts as a failure.
        Font? system = bundled is null && embedded is null ? TrySystemFont() : null;
        bool systemHasCjk = system is not null && SafeHasCjk(system);

        FontChoice choice = FontSourcePolicy.Decide(bundled is not null, embedded is not null, systemHasCjk);
        _hasCjk = choice.HasCjk;
        switch (choice.Source)
        {
            case FontSource.Bundled:
                _source = bundledSource;
                return bundled!;
            case FontSource.Embedded:
                _source = "OME.Assets.NotoSansJP-Regular.otf";
                return embedded!;
            default:
                if (system is not null)
                {
                    _source = choice.Detail;
                    return system;
                }

                // No system font either: keep the engine's default (Latin only) instead of creating an empty one.
                _source = "none (engine default)";
                _usingEngineDefault = true;
                return EngineDefaultFont();
        }
    }

    /// <summary>
    /// A system font, loaded from the font file the platform names — never a <see cref="SystemFont"/> object. A
    /// <c>SystemFont</c> resolves its family lazily, and when the platform names a family it cannot actually load, the
    /// load fails with an empty path and FreeType logs <c>Error loading font: ''</c> (the CI runner's state). Reading
    /// the file ourselves means a family is used only when a real file exists, and no empty-path load can happen.
    /// </summary>
    /// <param name="family">The family name that resolved, or an empty string.</param>
    /// <returns>A loaded font, or null when no family resolves to a readable file.</returns>
    public static Font? TrySystemFont(out string family)
    {
        family = _systemFamily;
        if (_systemProbeDone)
        {
            return _systemFont;
        }

        _systemProbeDone = true;
        // The smoke's "no font anywhere" switch covers this too: the CI runner the gate runs on may name a family it
        // cannot load, so the state has to be exercisable on a host where one would.
        if (HasArgument("--font-none"))
        {
            return null;
        }

        foreach (string name in SystemNames)
        {
            try
            {
                string path = OS.GetSystemFontPath(name);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    continue;
                }

                Font font = new FontFile { Data = File.ReadAllBytes(path) };
                _systemFont = font;
                _systemFamily = name;
                family = name;
                return font;
            }
            catch (Exception error)
            {
                Warn($"system font '{name}': {error.GetType().Name}: {error.Message}");
            }
        }

        return null;
    }

    /// <summary>A system font, or null when none resolves (see the out-parameter overload).</summary>
    /// <returns>A loaded font, or null.</returns>
    public static Font? TrySystemFont() => TrySystemFont(out _);

    /// <summary>The engine's own default font: the UI keeps it when no custom font could be resolved.</summary>
    private static Font EngineDefaultFont()
    {
        try
        {
            Font? fallback = ThemeDB.FallbackFont;
            if (fallback is not null)
            {
                return fallback;
            }
        }
        catch (Exception error)
        {
            Warn($"ThemeDB.FallbackFont: {error.GetType().Name}: {error.Message}");
        }

        return new FontFile();
    }

    /// <summary>Finds the first usable bundled font; an explicit <c>--font-file=&lt;path&gt;</c> wins over the candidates.</summary>
    private static Font? FindBundled(out string source)
    {
        source = "bundled";
        if (FontOverride() is { Length: > 0 } explicitPath)
        {
            Font? explicitFont = TryLoad(explicitPath);
            if (explicitFont is not null && SafeHasCjk(explicitFont))
            {
                source = explicitPath;
                return explicitFont;
            }
        }

        foreach (string path in BundledCandidates)
        {
            Font? bundled = TryLoad(path);
            if (bundled is not null && SafeHasCjk(bundled))
            {
                source = path;
                return bundled;
            }
        }

        // The single package also ships the font next to the executable, which is a plain file on
        // device even when the exporter left it out of the .pck.
        string besideExecutable = PathOfBundleFont();
        if (besideExecutable.Length > 0)
        {
            Font? bundled = TryLoad(besideExecutable);
            if (bundled is not null && SafeHasCjk(bundled))
            {
                source = besideExecutable;
                return bundled;
            }
        }

        return null;
    }

    /// <summary>The <c>--font-file=&lt;path&gt;</c> argument: a font a caller (a smoke run, a debug build) names directly.</summary>
    private static string? FontOverride()
    {
        try
        {
            foreach (string argument in OS.GetCmdlineUserArgs())
            {
                if (argument.StartsWith("--font-file=", StringComparison.Ordinal))
                {
                    string path = argument["--font-file=".Length..];
                    return string.IsNullOrWhiteSpace(path) ? null : path;
                }
            }
        }
        catch (Exception)
        {
            // A command line that cannot be read means no override.
        }

        return null;
    }

    /// <summary>Whether a bare argument is present on the command line.</summary>
    /// <param name="flag">The argument, e.g. <c>--font-none</c>.</param>
    /// <returns>Whether it is there.</returns>
    private static bool HasArgument(string flag)
    {
        try
        {
            return Array.IndexOf(OS.GetCmdlineUserArgs(), flag) >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SafeHasCjk(Font font)
    {
        try
        {
            return font.HasChar('创') && font.HasChar('的');
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Whether a font can draw one character; a font that throws counts as "no".</summary>
    /// <param name="font">The font to ask.</param>
    /// <param name="value">The character.</param>
    /// <returns>Whether the glyph exists.</returns>
    private static bool SafeCanDraw(Font font, char value)
    {
        try
        {
            return font.HasChar(value);
        }
        catch (Exception)
        {
            return false;
        }
    }


    /// <summary>
    /// The bundled font next to the executable, i.e. <c>&lt;App&gt;.app/Assets/fonts/NotoSansSC-Regular.otf</c>.
    /// Empty when it is not there, so the candidate list stays a plain read on the pack.
    /// </summary>
    private static string PathOfBundleFont()
    {
        try
        {
            string basePath = OS.GetExecutablePath();
            if (string.IsNullOrEmpty(basePath))
            {
                return string.Empty;
            }

            string directory = Path.GetDirectoryName(basePath) ?? string.Empty;
            string candidate = Path.Combine(directory, "Assets", "fonts", "NotoSansSC-Regular.otf");
            return File.Exists(candidate) ? candidate : string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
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

            bool virtualPath = path.StartsWith("res://", StringComparison.Ordinal)
                               || path.StartsWith("user://", StringComparison.Ordinal);
            if (virtualPath)
            {
                // FileExists answers without printing an engine error for a missing path, which keeps a package with no
                // fonts from filling the log with ERROR lines that look like a failure.
                if (!Godot.FileAccess.FileExists(path))
                {
                    return null;
                }

                Godot.FileAccess? packed = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
                if (packed is not null)
                {
                    byte[] packedBytes = packed.GetBuffer((long)packed.GetLength());
                    packed.Close();
                    return new FontFile { Data = packedBytes };
                }

                return null;
            }

            // A plain path (the --font-file= argument): the globalized form first, then the path as given.
            string global = ProjectSettings.GlobalizePath(path);
            if (File.Exists(global))
            {
                return new FontFile { Data = File.ReadAllBytes(global) };
            }

            if (File.Exists(path))
            {
                return new FontFile { Data = File.ReadAllBytes(path) };
            }
        }
        catch (Exception error)
        {
            Warn($"{path}: {error.GetType().Name}: {error.Message}");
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
            try
            {
                if (!string.Equals(assembly.GetName().Name, "OME", StringComparison.Ordinal))
                {
                    continue;
                }

                using Stream? stream = assembly.GetManifestResourceStream("OME.Assets.NotoSansJP-Regular.otf");
                if (stream is null)
                {
                    return null;
                }

                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return new FontFile { Data = buffer.ToArray() };
            }
            catch (Exception error)
            {
                Warn($"embedded Noto: {error.GetType().Name}: {error.Message}");
            }
        }

        return null;
    }

    private static void Warn(string message)
    {
        try
        {
            GD.PushWarning($"[shell] font {message}");
        }
        catch (Exception)
        {
            // A warning is not worth failing over.
        }
    }

    /// <summary>Every candidate the resolution tries, for a log line or a report.</summary>
    public static IReadOnlyList<string> Candidates => BundledCandidates;
}
