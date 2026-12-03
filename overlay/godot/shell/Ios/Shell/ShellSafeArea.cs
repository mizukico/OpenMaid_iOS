using System;
using System.Globalization;
using Godot;

namespace IosShell;

/// <summary>
/// The screen's unusable edges, in the shell's logical units: the notch/Dynamic Island at the top and the Home indicator
/// at the bottom. The pages inset their layout by these so the bottom navigation is never under the indicator.
/// </summary>
/// <remarks>
/// <para>
/// <c>DisplayServer.GetDisplaySafeArea()</c> reports the safe rectangle in device pixels, while the shell lays out in
/// logical units (1280×720 scaled by the project's <c>canvas_items</c> stretch). The conversion is proportional — the
/// ratio of the logical viewport to the screen — which needs no assumption about the device scale.
/// </para>
/// <para>
/// A platform that reports no safe area (desktop, or a runner without a display) is not an error: the insets become
/// zero and one line says so, so a phone report can tell "no notch" from "the API failed".
/// </para>
/// </remarks>
internal static class ShellSafeArea
{
    /// <summary>The command-line override a smoke run uses: <c>--safe-area=left,top,right,bottom</c> in logical units.</summary>
    public const string OverrideFlag = "--safe-area=";

    private static bool _logged;

    /// <summary>The insets in logical units: X = left, Y = top, Z = right, W = bottom.</summary>
    /// <param name="page">A page whose viewport gives the logical size.</param>
    /// <returns>Insets; all zero when the platform reports none.</returns>
    public static Vector4 Insets(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (ParseOverride() is { } forced)
        {
            if (!_logged)
            {
                _logged = true;
                GD.Print($"[shell] safe-area override left={forced.X:0.#} top={forced.Y:0.#} "
                         + $"right={forced.Z:0.#} bottom={forced.W:0.#}");
            }

            return forced;
        }

        try
        {
            Rect2I area = DisplayServer.GetDisplaySafeArea();
            Vector2I screen = DisplayServer.ScreenGetSize();
            if (area.Size.X <= 0 || area.Size.Y <= 0 || screen.X <= 0 || screen.Y <= 0)
            {
                LogOnce("none", Vector4.Zero, "the platform reported an empty rectangle");
                return Vector4.Zero;
            }

            // Logical viewport vs. the screen: the same ratio the renderer uses to scale the canvas.
            Vector2 logical = page.GetViewportRect().Size;
            float scaleX = logical.X / screen.X;
            float scaleY = logical.Y / screen.Y;
            var insets = new Vector4(
                area.Position.X * scaleX,
                area.Position.Y * scaleY,
                (screen.X - area.End.X) * scaleX,
                (screen.Y - area.End.Y) * scaleY);
            LogOnce("device", insets, $"screen={screen.X}x{screen.Y} area={area.Position.X},{area.Position.Y} "
                                      + $"{area.Size.X}x{area.Size.Y} logical={logical.X:0}x{logical.Y:0}");
            return insets;
        }
        catch (Exception error)
        {
            LogOnce("none", Vector4.Zero, $"{error.GetType().Name}: {error.Message}");
            return Vector4.Zero;
        }
    }

    private static void LogOnce(string source, Vector4 insets, string detail)
    {
        if (_logged)
        {
            return;
        }

        _logged = true;
        GD.Print($"[shell] safe-area source={source} left={insets.X:0.#} top={insets.Y:0.#} "
                 + $"right={insets.Z:0.#} bottom={insets.W:0.#} ({detail})");
    }

    private static Vector4? ParseOverride()
    {
        try
        {
            foreach (string argument in OS.GetCmdlineUserArgs())
            {
                if (!argument.StartsWith(OverrideFlag, StringComparison.Ordinal))
                {
                    continue;
                }

                string[] parts = argument[OverrideFlag.Length..].Split(',');
                if (parts.Length != 4)
                {
                    return null;
                }

                var value = new Vector4();
                for (int index = 0; index < 4; index++)
                {
                    if (!float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    {
                        return null;
                    }

                    value[index] = parsed;
                }

                return value;
            }
        }
        catch (Exception)
        {
            // An unreadable command line means no override.
        }

        return null;
    }
}
