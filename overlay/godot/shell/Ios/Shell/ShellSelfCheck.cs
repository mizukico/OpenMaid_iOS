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
/// The line itself is a <see cref="Label"/> added as the first row of the page's <c>Layout</c>, so it participates in the
/// same layout as everything else: if it shows and the Chinese does not, the layout works and only the glyphs are
/// missing.
/// </para>
/// </remarks>
internal static class ShellSelfCheck
{
    /// <summary>The leading token a report greps.</summary>
    public const string Prefix = "SHELL OK";

    /// <summary>The probe characters the line reports on (Latin, digits, two game hanzi).</summary>
    public const string Probe = ShellTheme.GlyphProbe;

    /// <summary>Builds the ASCII line for one page.</summary>
    /// <param name="page">Short page name, e.g. <c>boot</c> or <c>library</c>.</param>
    /// <param name="extra">The page's own <c>key=value</c> fields, e.g. <c>data=guidance games=0</c>.</param>
    /// <returns>One ASCII line.</returns>
    public static string Line(string page, string extra = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);

        Font font = ShellTheme.Font;
        (int covered, int total) = ShellTheme.GlyphCount(font);
        var system = new SystemFont { FontNames = ShellTheme.SystemNames, AllowSystemFallback = true };
        (int systemCovered, int systemTotal) = ShellTheme.GlyphCount(system);
        string systemName = system.GetFontName();

        var line = new StringBuilder(160);
        line.Append(Prefix)
            .Append(" | page=").Append(page)
            .Append(" | font=").Append(ShellTheme.FamilyName)
            .Append(" | src=").Append(ShellTheme.Source)
            .Append(" | glyphs=").Append(covered).Append('/').Append(total)
            .Append(" | sys=").Append(string.IsNullOrWhiteSpace(systemName) ? "?" : systemName)
            .Append(" glyphs=").Append(systemCovered).Append('/').Append(systemTotal);
        if (extra.Length > 0)
        {
            line.Append(" | ").Append(extra);
        }

        line.Append(ShellTheme.HasCjk ? " | hint=ok" : " | hint=font-missing-cjk");
        return line.ToString();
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

        ShellTheme.Install(page);

        var label = new Label
        {
            Name = "SelfCheck",
            Text = Line(name, extra),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeColorOverride("font_color", new Color(0.55f, 0.95f, 0.55f));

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
        label.Text = Line(page, extra);
        GD.Print($"[selfcheck] {label.Text}");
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
}
