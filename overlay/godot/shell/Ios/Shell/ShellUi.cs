using System;
using Godot;

namespace IosShell;

/// <summary>
/// The shell's shared look and its last line of defence: every page draws a background and visible, explicitly styled
/// controls, and a page that throws shows an ASCII error page instead of leaving the screen black.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why explicit style boxes.</b> Godot's default theme draws buttons so faintly that on this near-black background a
/// button with no text (a missing CJK font) reads as nothing at all — indistinguishable from "the scene never ran".
/// Every control the shell creates therefore gets a <see cref="StyleBoxFlat"/> with a visible fill and border, so the UI
/// is legible before any font question is answered.
/// </para>
/// <para>
/// <b>Why a guard.</b> A Godot signal handler that throws is logged and swallowed by the engine, but an exception thrown
/// inside <c>_Ready</c> aborts that node's setup and leaves a half-built scene — on a phone that looks like a black
/// screen with no way to tell why. <see cref="Guard"/> turns that into a readable screen with the exception type and the
/// first stack frames, so the next device run reports the fault instead of hiding it.
/// </para>
/// </remarks>
internal static class ShellUi
{
    /// <summary>The page background (near black, but not black: a black screen must mean "nothing drew").</summary>
    public static readonly Color Background = new(0.06f, 0.06f, 0.09f, 1f);

    /// <summary>Body text colour.</summary>
    public static readonly Color Ink = new(0.93f, 0.93f, 0.96f, 1f);

    /// <summary>Secondary text colour.</summary>
    public static readonly Color Muted = new(0.72f, 0.75f, 0.82f, 1f);

    /// <summary>The self-check line's colour.</summary>
    public static readonly Color Ok = new(0.55f, 0.95f, 0.55f, 1f);

    /// <summary>Warning/error text colour.</summary>
    public static readonly Color Warn = new(1.0f, 0.78f, 0.4f, 1f);

    /// <summary>The button fill: clearly lighter than the page background.</summary>
    public static readonly Color ButtonFill = new(0.17f, 0.19f, 0.26f, 1f);

    /// <summary>The button border: visible even when the label is blank.</summary>
    public static readonly Color ButtonBorder = new(0.40f, 0.44f, 0.55f, 1f);

    /// <summary>Adds the page background if the page has none (kept at the back, ignoring the mouse).</summary>
    /// <param name="page">The page being built.</param>
    public static void AddBackground(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.GetNodeOrNull<ColorRect>("Background") is not null)
        {
            return;
        }

        var background = new ColorRect
        {
            Name = "Background",
            Color = Background,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        background.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        page.AddChild(background);
        page.MoveChild(background, 0);
    }

    /// <summary>The page margin in logical units, kept inside the safe area on top of the device insets.</summary>
    public const float Margin = 12f;

    /// <summary>A page's main column: the safe area inset, a small margin, and a fixed separation.</summary>
    /// <param name="page">The page being built.</param>
    /// <returns>The container, already added as the last child.</returns>
    public static VBoxContainer AddLayout(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var layout = new VBoxContainer { Name = "Layout" };
        layout.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        // The notch and the Home indicator are carved out first, then the page margin: in logical units, so the
        // bottom navigation can never sit under the indicator (the v0.2.3 device report).
        Vector4 safe = ShellSafeArea.Insets(page);
        layout.OffsetLeft = Margin + safe.X;
        layout.OffsetTop = Margin + safe.Y;
        layout.OffsetRight = -(Margin + safe.Z);
        layout.OffsetBottom = -(Margin + safe.W);
        layout.AddThemeConstantOverride("separation", 8);
        page.AddChild(layout);
        return layout;
    }

    /// <summary>
    /// A page whose rows can exceed a short screen (the settings page): the column scrolls inside the safe area instead
    /// of pushing its last row under the Home indicator.
    /// </summary>
    /// <param name="page">The page being built.</param>
    /// <returns>The scrolling column, already added.</returns>
    public static VBoxContainer AddScrollingLayout(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var scroll = new ScrollContainer { Name = "Scroll", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        Vector4 safe = ShellSafeArea.Insets(page);
        scroll.OffsetLeft = Margin + safe.X;
        scroll.OffsetTop = Margin + safe.Y;
        scroll.OffsetRight = -(Margin + safe.Z);
        scroll.OffsetBottom = -(Margin + safe.W);
        page.AddChild(scroll);

        var layout = new VBoxContainer { Name = "Layout", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(layout);
        return layout;
    }

    /// <summary>Styles a button so it is visible with or without a glyph: fill, border and light text.</summary>
    /// <param name="button">The button to style.</param>
    /// <returns>The same button, for chaining.</returns>
    public static Button Style(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        button.AddThemeStyleboxOverride("normal", Box(ButtonFill));
        button.AddThemeStyleboxOverride("hover", Box(new Color(0.24f, 0.27f, 0.36f, 1f)));
        button.AddThemeStyleboxOverride("pressed", Box(new Color(0.30f, 0.34f, 0.46f, 1f)));
        button.AddThemeStyleboxOverride("focus", Box(new Color(0.20f, 0.23f, 0.31f, 1f)));
        button.AddThemeStyleboxOverride("disabled", Box(new Color(0.12f, 0.13f, 0.17f, 1f), alphaBorder: 0.4f));
        button.AddThemeColorOverride("font_color", Ink);
        button.AddThemeColorOverride("font_hover_color", new Color(1f, 1f, 1f, 1f));
        button.AddThemeColorOverride("font_pressed_color", new Color(1f, 1f, 1f, 1f));
        button.AddThemeColorOverride("font_disabled_color", Muted);
        return button;
    }

    /// <summary>A styled button with an ASCII-readable label (the bracketed token always renders).</summary>
    /// <param name="token">The ASCII token, e.g. <c>[Games]</c>.</param>
    /// <param name="text">The Chinese label, when the font can draw it.</param>
    /// <param name="action">What the button does.</param>
    /// <returns>The button.</returns>
    public static Button Button(string token, string text, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var button = new Button { Text = $"{token} {text}".TrimEnd() };
        Style(button);
        button.Pressed += action;
        return button;
    }

    /// <summary>Styles every button under <paramref name="root"/>, including ones created after layout.</summary>
    /// <param name="root">The page (or any node) whose buttons to style.</param>
    public static void StyleAll(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (Node node in root.FindChildren("*", "Button", owned: false, recursive: true))
        {
            if (node is Button button)
            {
                Style(button);
            }
        }
    }

    /// <summary>A label with a colour and optional font size.</summary>
    /// <param name="text">The text.</param>
    /// <param name="colour">The colour; null keeps the theme's.</param>
    /// <param name="fontSize">The font size; 0 keeps the theme's.</param>
    /// <param name="wrap">Whether long lines wrap.</param>
    /// <returns>The label.</returns>
    public static Label Label(string text, Color? colour = null, int fontSize = 0, bool wrap = true)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = wrap ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off,
        };
        if (colour is { } value)
        {
            label.AddThemeColorOverride("font_color", value);
        }

        if (fontSize > 0)
        {
            label.AddThemeFontSizeOverride("font_size", fontSize);
        }

        return label;
    }

    /// <summary>How many pages have thrown since the process started; a smoke run counts them.</summary>
    public static int FailureCount { get; private set; }

    /// <summary>The page that threw last (<c>&lt;page&gt;._Ready</c>), for a report.</summary>
    public static string LastFailureWhere { get; private set; } = "";

    /// <summary>
    /// Runs a page's setup; on failure, shows the ASCII error page instead of leaving the screen blank. A page that
    /// throws cannot take the rest of the shell down with it.
    /// </summary>
    /// <param name="page">The page being built.</param>
    /// <param name="where">Where the setup ran, e.g. <c>GameLibrary._Ready</c>.</param>
    /// <param name="action">The setup to run.</param>
    /// <returns>Whether the setup completed.</returns>
    public static bool Guard(Control page, string where, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
            return true;
        }
        catch (Exception error)
        {
            FailureCount++;
            LastFailureWhere = where;
            ShowFatal(page, where, error);
            return false;
        }
    }

    /// <summary>
    /// The ASCII error page: a red background and the exception, drawn over whatever the page already had. Every step is
    /// itself guarded — a failure while reporting a failure must not produce the black screen we are avoiding.
    /// </summary>
    /// <param name="page">The page to cover.</param>
    /// <param name="where">Where the failure happened.</param>
    /// <param name="error">The exception.</param>
    public static void ShowFatal(Control page, string where, Exception error)
    {
        try
        {
            GD.PrintErr($"[shell] BOOT FAILED at {where}: {error.GetType().Name}: {error.Message}");
        }
        catch (Exception)
        {
            // Logging is not worth failing over.
        }

        // The crash is the one thing the player will need to hand over: write the same facts and the stack to the run
        // log, and put the path on the error page so a screenshot carries it even when the console is unreachable.
        string logPath = "no log";
        try
        {
            ShellStatus.RecordFailure(page, where, error);
            logPath = ShellStatus.Log?.Path ?? "no log";
            GD.Print($"[shell] fatal log={logPath}");
        }
        catch (Exception)
        {
            // Recording the failure must not fail the failure page.
        }

        try
        {
            var cover = new ColorRect
            {
                Name = "FatalCover",
                Color = new Color(0.30f, 0.04f, 0.06f, 1f),
                MouseFilter = Control.MouseFilterEnum.Stop,
            };
            cover.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            page.AddChild(cover);

            var text = new Label
            {
                Name = "FatalText",
                Text = Describe(where, error) + $"\n\nlog: {logPath}",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                VerticalAlignment = VerticalAlignment.Top,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            text.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            text.OffsetLeft = 16;
            text.OffsetTop = 16;
            text.OffsetRight = -16;
            text.OffsetBottom = -16;
            text.AddThemeColorOverride("font_color", new Color(1f, 0.94f, 0.94f, 1f));
            text.AddThemeFontSizeOverride("font_size", 15);
            page.AddChild(text);
        }
        catch (Exception secondary)
        {
            try
            {
                GD.PrintErr($"[shell] fatal page failed: {secondary.GetType().Name}: {secondary.Message}");
            }
            catch (Exception)
            {
                // Nothing left to do; the print above is best effort.
            }
        }
    }

    /// <summary>The ASCII text of the error page: the type, the message and the first three frames.</summary>
    /// <param name="where">Where the failure happened.</param>
    /// <param name="error">The exception.</param>
    /// <returns>Multi-line ASCII text.</returns>
    public static string Describe(string where, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var text = new System.Text.StringBuilder(512);
        text.Append("SHELL BOOT FAILED\n\n")
            .Append("where: ").Append(where).Append('\n')
            .Append(error.GetType().Name).Append(": ").Append(error.Message).Append('\n');

        string? stack = error.StackTrace;
        if (!string.IsNullOrWhiteSpace(stack))
        {
            text.Append('\n');
            string[] frames = stack.Split('\n');
            for (int index = 0; index < frames.Length && index < 3; index++)
            {
                text.Append(frames[index].Trim()).Append('\n');
            }
        }

        return text.ToString();
    }

    private static StyleBoxFlat Box(Color fill, float alphaBorder = 1f)
    {
        var box = new StyleBoxFlat
        {
            BgColor = fill,
            BorderColor = new Color(ButtonBorder, alphaBorder),
        };
        box.SetBorderWidthAll(1);
        box.SetCornerRadiusAll(4);
        box.SetContentMarginAll(8);
        return box;
    }
}
