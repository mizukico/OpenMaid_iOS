using System;
using System.Collections.Generic;
using System.Globalization;

namespace Ome.Platform.Ios;

/// <summary>A rectangle in logical units (no Godot type, so this model is unit-tested on a development host).</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
public readonly record struct PadRect(float X, float Y, float Width, float Height)
{
    /// <summary>The right edge.</summary>
    public float EndX => X + Width;

    /// <summary>The bottom edge.</summary>
    public float EndY => Y + Height;

    /// <summary>The centre.</summary>
    public (float X, float Y) Centre => (X + Width / 2f, Y + Height / 2f);

    /// <summary>Whether this rect stays inside <paramref name="outer"/> (half-pixel slack).</summary>
    /// <param name="outer">The container.</param>
    /// <returns>True when fully inside.</returns>
    public bool Inside(PadRect outer) =>
        X >= outer.X - 0.5f && Y >= outer.Y - 0.5f && EndX <= outer.EndX + 0.5f && EndY <= outer.EndY + 0.5f;

    /// <summary>Whether two rects overlap (touching edges do not count).</summary>
    /// <param name="other">The other rect.</param>
    /// <returns>True when they share pixels.</returns>
    public bool Intersects(PadRect other) =>
        X < other.EndX - 0.5f && other.X < EndX - 0.5f && Y < other.EndY - 0.5f && other.Y < EndY - 0.5f;
}

/// <summary>Which screen edge a control bar is docked to.</summary>
public enum BarEdge
{
    /// <summary>Left edge.</summary>
    Left,

    /// <summary>The default: the right edge.</summary>
    Right,

    /// <summary>Top edge.</summary>
    Top,

    /// <summary>Bottom edge.</summary>
    Bottom,
}

/// <summary>Where the bar sits: the nearest edge and how far along it (0 = start, 1 = end of the safe area).</summary>
/// <param name="Edge">The docked edge.</param>
/// <param name="Offset">Position along that edge, normalised to the safe area's length.</param>
public readonly record struct BarPlacement(BarEdge Edge, float Offset)
{
    /// <summary>The default: the right edge, a third of the way down.</summary>
    public static BarPlacement Default => new(BarEdge.Right, 0.33f);
}

/// <summary>How fast the cursor moves in mouse mode (the three steps the plan asks for).</summary>
public enum CursorSpeed
{
    /// <summary>Precise aim.</summary>
    Slow,

    /// <summary>The middle step, and the default.</summary>
    Normal,

    /// <summary>Crossing the screen in one swipe.</summary>
    Fast,
}

/// <summary>One item of the bar's long-press menu.</summary>
public enum BarMenuItem
{
    /// <summary>Hide every control; a downward swipe brings it back.</summary>
    Hide,

    /// <summary>Ask, then stop the engine and return to the library.</summary>
    Exit,

    /// <summary>Turn the touch-to-mouse layer on or off.</summary>
    MouseMode,

    /// <summary>Open the key panel.</summary>
    Keyboard,
}

/// <summary>A touch gesture the mouse layer has to tell apart.</summary>
public enum BarGesture
{
    /// <summary>Nothing worth acting on.</summary>
    None,

    /// <summary>A quick one-finger touch.</summary>
    Tap,

    /// <summary>A one-finger drag.</summary>
    Drag,

    /// <summary>A one-finger hold that did not move, then a drag.</summary>
    LongPress,

    /// <summary>A quick two-finger touch.</summary>
    TwoFingerTap,

    /// <summary>A two-finger drag: scrolling.</summary>
    TwoFingerDrag,

    /// <summary>A downward swipe while everything is hidden: bring the controls back.</summary>
    SwipeDown,
}

/// <summary>What a gesture ends up doing.</summary>
public enum BarAction
{
    /// <summary>Touches go to the game untouched (mouse mode off).</summary>
    None,

    /// <summary>Left button down, then up where the finger lifted.</summary>
    LeftClick,

    /// <summary>Left button held while the finger moves.</summary>
    LeftDrag,

    /// <summary>Right button down and up (two-finger tap).</summary>
    RightClick,

    /// <summary>Wheel notches (two-finger drag up or down).</summary>
    Scroll,

    /// <summary>Restore the hidden controls (swipe down anywhere).</summary>
    RestoreControls,
}

/// <summary>
/// The control bar's rules, kept out of the scene so they are testable on a development host (#W257): where a dragged
/// bar snaps, how its placement is written down and read back, the three cursor speeds, the four menu items, and what
/// each touch gesture does in and out of mouse mode.
/// </summary>
public static class ControlBarModel
{
    /// <summary>The bar's thickness across the edge it is docked to, in logical units.</summary>
    public const float Thickness = 56f;

    /// <summary>The four menu items, in the order the menu shows them.</summary>
    public static IReadOnlyList<BarMenuItem> Menu { get; } =
        [BarMenuItem.Hide, BarMenuItem.Exit, BarMenuItem.MouseMode, BarMenuItem.Keyboard];

    /// <summary>The menu item's Chinese label.</summary>
    /// <param name="item">The item.</param>
    /// <returns>Its label.</returns>
    public static string Label(BarMenuItem item) => item switch
    {
        BarMenuItem.Hide => "隐藏控制",
        BarMenuItem.Exit => "退出游戏",
        BarMenuItem.MouseMode => "鼠标模式",
        BarMenuItem.Keyboard => "键盘",
        _ => item.ToString(),
    };

    /// <summary>
    /// The edge a released bar docks to: the nearest one by the gap between the bar's centre and each edge, and the
    /// position along that edge normalised to the safe area. A tie goes to the right edge.
    /// </summary>
    /// <param name="bar">The bar's rect after the drag.</param>
    /// <param name="safe">The safe area it must stay inside.</param>
    /// <returns>The placement; the default when the inputs are degenerate.</returns>
    public static BarPlacement Snap(PadRect bar, PadRect safe)
    {
        if (safe.Width <= 0f || safe.Height <= 0f)
        {
            return BarPlacement.Default;
        }

        (float centreX, float centreY) = bar.Centre;
        float left = centreX - safe.X;
        float right = safe.EndX - centreX;
        float top = centreY - safe.Y;
        float bottom = safe.EndY - centreY;

        BarEdge edge = BarEdge.Right;
        float nearest = right;
        if (left < nearest) { edge = BarEdge.Left; nearest = left; }
        if (top < nearest) { edge = BarEdge.Top; nearest = top; }
        if (bottom < nearest) { edge = BarEdge.Bottom; nearest = bottom; }

        float offset = edge switch
        {
            BarEdge.Left or BarEdge.Right => Normalise(centreY - safe.Y, safe.Height),
            _ => Normalise(centreX - safe.X, safe.Width),
        };
        return new BarPlacement(edge, offset);
    }

    /// <summary>The rect a placement puts the bar in, clamped so the whole bar stays inside the safe area.</summary>
    /// <param name="placement">Where the bar is docked.</param>
    /// <param name="barLength">The bar's length along its edge.</param>
    /// <param name="safe">The safe area.</param>
    /// <returns>The bar's rect.</returns>
    public static PadRect Rect(BarPlacement placement, float barLength, PadRect safe)
    {
        float along = Math.Max(0f, safe.Height - barLength);
        float across = Math.Max(0f, safe.Width - barLength);
        float offset = Clamp(placement.Offset, 0f, 1f);
        return placement.Edge switch
        {
            BarEdge.Left => new PadRect(safe.X, safe.Y + offset * along, Thickness, barLength),
            BarEdge.Top => new PadRect(safe.X + offset * across, safe.Y, barLength, Thickness),
            BarEdge.Bottom => new PadRect(safe.X + offset * across, safe.EndY - Thickness, barLength, Thickness),
            _ => new PadRect(safe.EndX - Thickness, safe.Y + offset * along, Thickness, barLength),
        };
    }

    /// <summary>The placement as one line of text (what the settings file holds).</summary>
    /// <param name="placement">The placement.</param>
    /// <returns><c>edge=Right;offset=0.330</c>.</returns>
    public static string Format(BarPlacement placement) =>
        string.Create(CultureInfo.InvariantCulture,
                      $"edge={placement.Edge};offset={Clamp(placement.Offset, 0f, 1f):0.000}");

    /// <summary>Reads a placement back, falling back when the text is missing or nonsense.</summary>
    /// <param name="text">The stored text.</param>
    /// <param name="fallback">What to use when it cannot be read.</param>
    /// <returns>The placement.</returns>
    public static BarPlacement Parse(string? text, BarPlacement fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        BarEdge? edge = null;
        float? offset = null;
        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int split = part.IndexOf('=');
            if (split <= 0)
            {
                continue;
            }

            string name = part[..split].Trim();
            string value = part[(split + 1)..].Trim();
            if (name.Equals("edge", StringComparison.OrdinalIgnoreCase)
                && Enum.TryParse(value, ignoreCase: true, out BarEdge parsed))
            {
                edge = parsed;
            }
            else if (name.Equals("offset", StringComparison.OrdinalIgnoreCase)
                     && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
            {
                offset = Clamp(number, 0f, 1f);
            }
        }

        return edge is { } known && offset is { } along ? new BarPlacement(known, along) : fallback;
    }

    /// <summary>How far the pointer moves per touch pixel, for each speed step.</summary>
    /// <param name="speed">The step.</param>
    /// <returns>The multiplier (slow 0.6, normal 1.0, fast 1.6).</returns>
    public static float CursorScale(CursorSpeed speed) => speed switch
    {
        CursorSpeed.Slow => 0.6f,
        CursorSpeed.Normal => 1.0f,
        CursorSpeed.Fast => 1.6f,
        _ => 1.0f,
    };

    /// <summary>Cycles the speed step (the button walks slow → normal → fast → slow).</summary>
    /// <param name="speed">The current step.</param>
    /// <returns>The next step.</returns>
    public static CursorSpeed NextSpeed(CursorSpeed speed) => speed switch
    {
        CursorSpeed.Slow => CursorSpeed.Normal,
        CursorSpeed.Normal => CursorSpeed.Fast,
        _ => CursorSpeed.Slow,
    };

    /// <summary>The speed step as text for the settings file and the log.</summary>
    /// <param name="speed">The step.</param>
    /// <returns><c>Slow</c> / <c>Normal</c> / <c>Fast</c>.</returns>
    public static string FormatSpeed(CursorSpeed speed) => speed.ToString();

    /// <summary>Reads a speed step back, defaulting to the middle one.</summary>
    /// <param name="text">The stored text.</param>
    /// <returns>The step.</returns>
    public static CursorSpeed ParseSpeed(string? text) =>
        Enum.TryParse(text, ignoreCase: true, out CursorSpeed speed) ? speed : CursorSpeed.Normal;

    /// <summary>
    /// What a gesture does. With mouse mode off, touches belong to the game (<see cref="BarAction.None"/>); the swipe
    /// that restores hidden controls works in both states, because it is the only way back.
    /// </summary>
    /// <param name="gesture">The gesture the touch layer recognised.</param>
    /// <param name="mouseMode">Whether mouse mode is on.</param>
    /// <returns>The action.</returns>
    public static BarAction Resolve(BarGesture gesture, bool mouseMode)
    {
        if (gesture == BarGesture.SwipeDown)
        {
            return BarAction.RestoreControls;
        }

        if (!mouseMode)
        {
            return BarAction.None;
        }

        return gesture switch
        {
            BarGesture.Tap => BarAction.LeftClick,
            BarGesture.Drag or BarGesture.LongPress => BarAction.LeftDrag,
            BarGesture.TwoFingerTap => BarAction.RightClick,
            BarGesture.TwoFingerDrag => BarAction.Scroll,
            _ => BarAction.None,
        };
    }

    /// <summary>
    /// The event sequence an action produces, ignoring coordinates: a click is down+up, a drag starts down and ends up
    /// (the moves between are pointer motion), a scroll is one notch per <paramref name="notches"/>.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="notches">For a scroll: how many notches, positive down.</param>
    /// <returns>The events; empty for <see cref="BarAction.None"/> and <see cref="BarAction.RestoreControls"/>.</returns>
    public static IReadOnlyList<PadEvent> Events(BarAction action, int notches = 1)
    {
        switch (action)
        {
            case BarAction.LeftClick:
                return [new PadEvent(PadInputKind.MouseButton, "left", true),
                        new PadEvent(PadInputKind.MouseButton, "left", false)];
            case BarAction.RightClick:
                return [new PadEvent(PadInputKind.MouseButton, "right", true),
                        new PadEvent(PadInputKind.MouseButton, "right", false)];
            case BarAction.LeftDrag:
                return [new PadEvent(PadInputKind.MouseButton, "left", true),
                        new PadEvent(PadInputKind.MouseButton, "left", false)];
            case BarAction.Scroll:
                List<PadEvent> events = [];
                int count = Math.Max(1, Math.Abs(notches));
                for (int index = 0; index < count; index++)
                {
                    events.Add(new PadEvent(PadInputKind.Wheel, notches < 0 ? "wheel-up" : "wheel-down", true));
                }

                return events;
            default:
                return [];
        }
    }

    /// <summary>
    /// Moves a bar rect up so it no longer covers the bottom band (the dialogue text) — the spec's one place the bar may
    /// not sit, even when the bottom edge is the nearest one.
    /// </summary>
    /// <param name="bar">The bar's rect after snapping.</param>
    /// <param name="band">The dialogue band it must stay out of.</param>
    /// <param name="safe">The safe area, so the lift cannot push the bar off the top.</param>
    /// <returns>The lifted rect (unchanged when it does not overlap the band).</returns>
    public static PadRect LiftAboveBand(PadRect bar, PadRect band, PadRect safe)
    {
        if (!bar.Intersects(band))
        {
            return bar;
        }

        // A two-unit gap, not an exact touch: the band and the bar are floats, and "touching" at 0.2 px is a defect a
        // device would show as one row of text covered.
        float y = Math.Max(safe.Y, band.Y - bar.Height - 2f);
        return bar with { Y = y };
    }

    private static float Normalise(float value, float length) => length <= 0f ? 0.33f : Clamp(value / length, 0f, 1f);

    private static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
}
