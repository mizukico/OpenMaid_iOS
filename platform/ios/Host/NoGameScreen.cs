#if OME_IOS_PLATFORM
using System;
using Godot;
using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// The screen a launch stays on when the engine must not start: no game data yet (the first run of a fresh install), or a
/// real startup failure. It exists so that "no data" cannot abort the process — the previous behaviour was an uncaught
/// <c>GameNotInstalledException</c> inside <c>Main._Ready</c>, which meant a freshly installed package showed nothing at all
/// (audit #W152 H1).
/// </summary>
/// <remarks>
/// <para>
/// The wording is the port's own: yellow for "no data" with the import instructions (923 files, ≈5.08 GiB, flat, into
/// <c>&lt;Documents&gt;/Games/arterial/</c>), red for a failure with its reason. The text comes from the decision, so the
/// screen and the log line ("<c>[startup] no-game reason=…</c>") cannot disagree.
/// </para>
/// <para>
/// It is a plain <see cref="Control"/> on the scene root rather than a scene: the shell's own library scene is the
/// frontend's, and this must render even when the engine never initializes.
/// </para>
/// </remarks>
public static class NoGameScreen
{
    /// <summary>The Chinese font the engine stage copies into the pack (<c>stage_engine.sh</c>); the built-in font has no CJK
    /// glyphs, which is why the first device screenshot of this screen was all tofu.</summary>
    public const string FontResource = "res://Assets/fonts/NotoSansSC-Regular.otf";

    private static Font? _cachedFont;

    /// <summary>Adds the screen over <paramref name="parent"/> and returns it.</summary>
    /// <param name="parent">The scene root (<c>Main</c> itself when called from <c>_Ready</c>).</param>
    /// <param name="decision">What startup decided; its sentence is shown.</param>
    public static Control Show(Node parent, in StartupDecision decision)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var screen = new ColorRect
        {
            Name = "IosStartupScreen",
            Color = new Color(0.06f, 0.06f, 0.08f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        screen.SetAnchorsPreset(Control.LayoutPreset.FullRect);

        var label = new Label
        {
            Name = "Message",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Text = decision.Message,
            Modulate = decision.Outcome == StartupOutcome.NoGame
                ? new Color(1.0f, 0.85f, 0.45f)     // yellow: the data is not there yet
                : new Color(1.0f, 0.45f, 0.45f),    // red: a real failure
        };
        Font font = LoadFont();
        label.AddThemeFontOverride("font", font);
        label.AddThemeFontSizeOverride("font_size", 22);
        label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        label.OffsetLeft = 48;
        label.OffsetTop = 48;
        label.OffsetRight = -48;
        label.OffsetBottom = -48;
        screen.AddChild(label);
        parent.AddChild(screen);
        GD.Print($"[startup] screen outcome={decision.Outcome} detail={decision.Detail}");
        return screen;
    }

    /// <summary>
    /// The font the screen draws with: the bundled Noto Sans SC when it is in the pack, otherwise Godot's fallback (which has
    /// no Chinese glyphs — the log line says which one was used, so tofu is never a mystery).
    /// </summary>
    /// <remarks>
    /// A <see cref="FontFile"/> with its <c>Data</c> set, not a <see cref="SystemFont"/>: a system font on iOS is resolved by
    /// family name and the shell already lost a screen to that. Reading the pack file is the one path that works from a
    /// plain <see cref="Control"/> without a Theme.
    /// </remarks>
    private static Font LoadFont()
    {
        if (_cachedFont is not null) return _cachedFont;
        try
        {
            byte[] bytes = Godot.FileAccess.GetFileAsBytes(FontResource);
            if (bytes is { Length: > 0 })
            {
                _cachedFont = new FontFile { Data = bytes };
                GD.Print($"[ui] font={FontResource} ok ({bytes.Length} bytes)");
                return _cachedFont;
            }

            GD.PushWarning($"[ui] font={FontResource} missing (0 bytes); falling back");
        }
        catch (Exception error)
        {
            GD.PushWarning($"[ui] font={FontResource} unreadable ({error.GetType().Name}: {error.Message}); falling back");
        }

        _cachedFont = ThemeDB.FallbackFont;
        GD.Print($"[ui] font=ThemeDB.FallbackFont fallback");
        return _cachedFont;
    }
}
#endif
