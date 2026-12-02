using System;
using System.Text;
using Godot;

namespace IosShell;

/// <summary>
/// One ASCII line at the top of every page that says whether the shell's text path works and which font answered: the
/// line is deliberately Latin-only, so it renders even when the Chinese font is missing — that difference is what tells
/// "the font has no CJK glyphs" apart from "the scene never drew anything".
/// </summary>
/// <remarks>
/// <para>
/// The fields are fixed so a screenshot is enough to diagnose a device: <c>page</c> (which scene is up), <c>font</c> and
/// <c>src</c> (the family actually applied and where it came from), <c>glyphs</c> (how many of the probe characters that
/// font can draw), <c>sys</c> (what a plain <c>SystemFont</c> resolves to and can draw), the page's own extra fields
/// (e.g. the library's data state), and <c>hint</c> — <c>ok</c> or <c>font-missing-cjk</c>.
/// </para>
/// <para>
/// <b>Nothing here may throw, either.</b> The line exists to report a broken font; if building it failed the page would
/// lose its one tool for saying so, so every step is guarded and the fallback is a shorter ASCII line that still names
/// the page and the missing-CJK hint.
/// </para>
/// </remarks>
internal static class ShellSelfCheck
{
    /// <summary>The leading token a report greps.</summary>
    public const string Prefix = "SHELL OK";

    /// <summary>The probe characters the line reports on (Latin, digits, two game hanzi).</summary>
    public const string Probe = ShellTheme.GlyphProbe;

    /// <summary>Builds the ASCII line for one page; never throws.</summary>
    /// <param name="page">Short page name, e.g. <c>boot</c> or <c>library</c>.</param>
    /// <param name="extra">The page's own <c>key=value</c> fields, e.g. <c>data=guidance games=0</c>.</param>
    /// <returns>One ASCII line.</returns>
    public static string Line(string page, string extra = "")
    {
        string name = string.IsNullOrWhiteSpace(page) ? "?" : page;
        try
        {
            Font font = ShellTheme.Font;
            (int covered, int total) = ShellTheme.GlyphCount(font);
            // The system font is only asked for, never created blind: an unresolved SystemFont would log a FreeType
            // error for its empty path, which the headless gate rightly treats as a failure.
            Font? system = ShellTheme.TrySystemFont();
            (int systemCovered, int systemTotal) = system is null
                ? (0, ShellTheme.GlyphProbe.Length)
                : ShellTheme.GlyphCount(system);
            string systemName = system is null ? "none" : DescribeFamily(system);

            var line = new StringBuilder(160);
            line.Append(Prefix)
                .Append(" | page=").Append(name)
                .Append(" | font=").Append(ShellTheme.FamilyName)
                .Append(" | src=").Append(ShellTheme.Source)
                .Append(" | glyphs=").Append(covered).Append('/').Append(total)
                .Append(" | theme=").Append(ShellTheme.Installed ? "applied" : "engine-default")
                .Append(" | sys=").Append(systemName)
                .Append(" glyphs=").Append(systemCovered).Append('/').Append(systemTotal);
            if (extra.Length > 0)
            {
                line.Append(" | ").Append(extra);
            }

            line.Append(ShellTheme.HasCjk ? " | hint=ok" : " | hint=font-missing-cjk");
            return line.ToString();
        }
        catch (Exception error)
        {
            // Still an ASCII line, still names the page and the hint: the self-check must report even when it fails.
            return $"{Prefix} | page={name} | selfcheck-failed={error.GetType().Name} | hint=font-missing-cjk";
        }
    }

    /// <summary>
    /// Adds the line to a page as the first row of its <c>Layout</c> (or as a direct child when the page builds no
    /// layout), installs the UI font on the page, and returns the label so the page can refresh it.
    /// </summary>
    /// <param name="page">The page being shown.</param>
    /// <param name="name">Short page name.</param>
    /// <param name="extra">The page's own fields; may be empty.</param>
    /// <returns>The label, for pages that update it later.</returns>
    public static Label Add(Control page, string name, string extra = "")
    {
        ArgumentNullException.ThrowIfNull(page);

        var label = new Label
        {
            Name = "SelfCheck",
            Text = Line(name, extra),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        try
        {
            label.AddThemeColorOverride("font_color", ShellUi.Ok);
            label.AddThemeFontSizeOverride("font_size", 14);
            ShellTheme.Install(page);

            Control? layout = page.GetNodeOrNull<Control>("Layout");
            if (layout is not null)
            {
                layout.AddChild(label);
                layout.MoveChild(label, 0);
            }
            else
            {
                page.AddChild(label);
            }
        }
        catch (Exception error)
        {
            // The label is still returned and can still show the fallback text: put it on the page by any means.
            try
            {
                if (label.GetParent() is null)
                {
                    page.AddChild(label);
                }
            }
            catch (Exception secondary)
            {
                GD.PrintErr($"[selfcheck] attach failed: {secondary.GetType().Name}: {secondary.Message}");
            }

            GD.PrintErr($"[selfcheck] style/theme failed: {error.GetType().Name}: {error.Message}");
        }

        GD.Print($"[selfcheck] {label.Text}");
        return label;
    }

    /// <summary>Refreshes an existing self-check label (the page's state changed, e.g. after a rescan).</summary>
    /// <param name="label">The label <see cref="Add"/> returned.</param>
    /// <param name="page">Short page name.</param>
    /// <param name="extra">The page's current fields.</param>
    public static void Refresh(Label label, string page, string extra = "")
    {
        ArgumentNullException.ThrowIfNull(label);
        try
        {
            label.Text = Line(page, extra);
            GD.Print($"[selfcheck] {label.Text}");
        }
        catch (Exception error)
        {
            GD.PrintErr($"[selfcheck] refresh failed: {error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>
    /// The import guidance in Latin characters, shown when no font with Chinese glyphs could be found: the answer to
    /// "do I need to put the game data in" must be readable even then.
    /// </summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <returns>An ASCII paragraph naming the target directory and the required files.</returns>
    public static string AsciiGuidance(string documentsDirectory) =>
        "NO CJK FONT (see SHELL OK line) - ASCII guidance:\n"
        + $"No game data yet. Put the files FLAT into: {documentsDirectory}/Games/arterial/\n"
        + "Required: SYSTEM4.BIN, SYS4INI.BIN, DATA1.ALF..DATA6.ALF, and APPEND0N.AAI with its APPEND0N.ALF.\n"
        + "The shell itself needs no game data to open; the library lists whatever is there and explains what is missing.";

    private static string DescribeFamily(Font font)
    {
        try
        {
            string name = font.GetFontName();
            return string.IsNullOrWhiteSpace(name) ? "?" : name;
        }
        catch (Exception)
        {
            return "?";
        }
    }
}
