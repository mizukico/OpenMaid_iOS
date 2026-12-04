using System;
using System.Collections.Generic;
using System.Linq;

namespace Ome.Platform.Ios;

/// <summary>What a pad button injects.</summary>
public enum PadInputKind
{
    /// <summary>A keyboard event (Win32 virtual key / Godot key + unicode).</summary>
    Key,

    /// <summary>A mouse button, at the pointer position the caller gives.</summary>
    MouseButton,

    /// <summary>A vertical wheel notch: -1 up, +1 down.</summary>
    Wheel,
}

/// <summary>How long a button's input is held.</summary>
public enum PadHold
{
    /// <summary>Press and release at once (one tap).</summary>
    Tap,

    /// <summary>Press on touch-down, release on touch-up: skipping, arrows in a menu.</summary>
    Hold,
}

/// <summary>One pad page.</summary>
public enum PadPage
{
    /// <summary>Esc, Ctrl, Enter, space, right button, wheel, Tab and the arrows.</summary>
    Keys,

    /// <summary>Letters, digits and the punctuation a name field needs.</summary>
    Text,
}

/// <summary>One button of the on-screen control pad: what it means and what it injects.</summary>
/// <param name="Id">Stable id (the log line and the tests use it).</param>
/// <param name="Label">What the button shows.</param>
/// <param name="Kind">Key, mouse button or wheel.</param>
/// <param name="Code">The key's Godot name (<c>Escape</c>, <c>Ctrl</c>, <c>A</c>, <c>Period</c>…) or the character.</param>
/// <param name="Hold">Tap or hold.</param>
/// <param name="Page">Which page the button lives on.</param>
public readonly record struct PadButton(string Id, string Label, PadInputKind Kind, string Code,
                                       PadHold Hold = PadHold.Tap, PadPage Page = PadPage.Keys);

/// <summary>One injected event, in the engine's own words (no Godot type, so it is unit-tested on a desktop).</summary>
/// <param name="Kind">Key, mouse button or wheel.</param>
/// <param name="Code">The key name / character, the mouse button name, or <c>wheel-up</c> / <c>wheel-down</c>.</param>
/// <param name="Pressed">Pressed or released (wheel: always pressed).</param>
public readonly record struct PadEvent(PadInputKind Kind, string Code, bool Pressed);

/// <summary>
/// The on-screen control pad's button table and its event sequences (#W248). One file holds every button, so another
/// key (F5 quicksave, F9 load) is a line here and no change in the UI code.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this lives in the platform layer.</b> A panel that only draws buttons is decoration. The sequence a press
/// produces — one down, one up, or a down held until the finger lifts — is the part that must be right, and it can be
/// proven on a development host without Godot: <see cref="Session"/> turns a button and a phase into
/// <see cref="PadEvent"/>s, and the shell's only job is to convert those into Godot input events.
/// </para>
/// <para>
/// <b>Where the codes come from.</b> The engine translates Godot's <c>InputEventKey</c> through
/// <c>Win32VirtualKeyTranslator</c> (physical keycode, then keycode) and queues <c>_waits.Key(vk, pressed)</c>; mouse
/// buttons go through <c>_waits.MouseButton(0|1, pressed, x, y)</c> and the wheel through <c>_waits.MouseWheel(±120)</c>.
/// The names here are Godot's <c>Key</c> enum names for exactly that reason.
/// </para>
/// </remarks>
public static class ControlPadLayout
{
    /// <summary>Every button, grouped by page, in display order.</summary>
    public static IReadOnlyList<PadButton> Buttons { get; } =
    [
        // Page one: the keys a phone has no way to press.
        new("escape", "ESC", PadInputKind.Key, "Escape"),
        new("enter", "回车", PadInputKind.Key, "Enter"),
        new("space", "空格", PadInputKind.Key, "Space"),
        new("ctrl", "Ctrl（按住跳过）", PadInputKind.Key, "Ctrl", PadHold.Hold),
        new("right", "右键", PadInputKind.MouseButton, "right"),
        new("mouse-left", "左键", PadInputKind.MouseButton, "left"),
        new("wheel-up", "滚轮上", PadInputKind.Wheel, "wheel-up"),
        new("wheel-down", "滚轮下", PadInputKind.Wheel, "wheel-down"),
        new("tab", "Tab", PadInputKind.Key, "Tab"),
        new("up", "↑", PadInputKind.Key, "Up", PadHold.Hold),
        new("down", "↓", PadInputKind.Key, "Down", PadHold.Hold),
        new("left", "←", PadInputKind.Key, "Left", PadHold.Hold),
        new("right-arrow", "→", PadInputKind.Key, "Right", PadHold.Hold),
        new("page-up", "PageUp", PadInputKind.Key, "Pageup"),
        new("page-down", "PageDown", PadInputKind.Key, "Pagedown"),
        new("f5", "F5 快存", PadInputKind.Key, "F5"),
        new("f9", "F9 快读", PadInputKind.Key, "F9"),

        // Page two: what a name field needs. Letters and digits are the Godot key names; punctuation is the character.
        new("a", "A", PadInputKind.Key, "A", Page: PadPage.Text), new("b", "B", PadInputKind.Key, "B", Page: PadPage.Text),
        new("c", "C", PadInputKind.Key, "C", Page: PadPage.Text), new("d", "D", PadInputKind.Key, "D", Page: PadPage.Text),
        new("e", "E", PadInputKind.Key, "E", Page: PadPage.Text), new("f", "F", PadInputKind.Key, "F", Page: PadPage.Text),
        new("g", "G", PadInputKind.Key, "G", Page: PadPage.Text), new("h", "H", PadInputKind.Key, "H", Page: PadPage.Text),
        new("i", "I", PadInputKind.Key, "I", Page: PadPage.Text), new("j", "J", PadInputKind.Key, "J", Page: PadPage.Text),
        new("k", "K", PadInputKind.Key, "K", Page: PadPage.Text), new("l", "L", PadInputKind.Key, "L", Page: PadPage.Text),
        new("m", "M", PadInputKind.Key, "M", Page: PadPage.Text), new("n", "N", PadInputKind.Key, "N", Page: PadPage.Text),
        new("o", "O", PadInputKind.Key, "O", Page: PadPage.Text), new("p", "P", PadInputKind.Key, "P", Page: PadPage.Text),
        new("q", "Q", PadInputKind.Key, "Q", Page: PadPage.Text), new("r", "R", PadInputKind.Key, "R", Page: PadPage.Text),
        new("s", "S", PadInputKind.Key, "S", Page: PadPage.Text), new("t", "T", PadInputKind.Key, "T", Page: PadPage.Text),
        new("u", "U", PadInputKind.Key, "U", Page: PadPage.Text), new("v", "V", PadInputKind.Key, "V", Page: PadPage.Text),
        new("w", "W", PadInputKind.Key, "W", Page: PadPage.Text), new("x", "X", PadInputKind.Key, "X", Page: PadPage.Text),
        new("y", "Y", PadInputKind.Key, "Y", Page: PadPage.Text), new("z", "Z", PadInputKind.Key, "Z", Page: PadPage.Text),
        new("0", "0", PadInputKind.Key, "0", Page: PadPage.Text), new("1", "1", PadInputKind.Key, "1", Page: PadPage.Text),
        new("2", "2", PadInputKind.Key, "2", Page: PadPage.Text), new("3", "3", PadInputKind.Key, "3", Page: PadPage.Text),
        new("4", "4", PadInputKind.Key, "4", Page: PadPage.Text), new("5", "5", PadInputKind.Key, "5", Page: PadPage.Text),
        new("6", "6", PadInputKind.Key, "6", Page: PadPage.Text), new("7", "7", PadInputKind.Key, "7", Page: PadPage.Text),
        new("8", "8", PadInputKind.Key, "8", Page: PadPage.Text), new("9", "9", PadInputKind.Key, "9", Page: PadPage.Text),
        new("period", ".", PadInputKind.Key, ".", Page: PadPage.Text),
        new("minus", "-", PadInputKind.Key, "-", Page: PadPage.Text),
        new("underscore", "_", PadInputKind.Key, "_", Page: PadPage.Text),
        new("at", "@", PadInputKind.Key, "@", Page: PadPage.Text),
        new("back", "退格", PadInputKind.Key, "Backspace", Page: PadPage.Text),
        new("text-enter", "回车", PadInputKind.Key, "Enter", Page: PadPage.Text),
        new("space2", "空格", PadInputKind.Key, "Space", Page: PadPage.Text),
    ];

    /// <summary>The buttons of one page, in display order.</summary>
    /// <param name="page">The page.</param>
    /// <returns>Its buttons.</returns>
    public static IReadOnlyList<PadButton> Page(PadPage page) => Buttons.Where(b => b.Page == page).ToList();

    /// <summary>One button by id, or null.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The button.</returns>
    public static PadButton? Find(string id) => Buttons.Where(b => b.Id == id).Cast<PadButton?>().FirstOrDefault();

    /// <summary>
    /// One press: the events it produces now. A tap gives down and up; a hold gives the down only, and
    /// <see cref="Release"/> gives the up when the finger lifts.
    /// </summary>
    /// <param name="button">The button that was pressed.</param>
    /// <returns>The events to inject, in order.</returns>
    public static IReadOnlyList<PadEvent> Press(PadButton button)
    {
        if (button.Kind == PadInputKind.Wheel)
        {
            // A wheel notch is one WM_MOUSEWHEEL: no release exists.
            return [new PadEvent(PadInputKind.Wheel, button.Code, Pressed: true)];
        }

        List<PadEvent> events = [new PadEvent(button.Kind, button.Code, Pressed: true)];
        if (button.Hold == PadHold.Tap)
        {
            events.Add(new PadEvent(button.Kind, button.Code, Pressed: false));
        }

        return events;
    }

    /// <summary>The release a held button still owes; empty for a tap or a wheel notch.</summary>
    /// <param name="button">The button released.</param>
    /// <returns>The events to inject (one key/button up, or none).</returns>
    public static IReadOnlyList<PadEvent> Release(PadButton button) =>
        button.Hold == PadHold.Hold && button.Kind != PadInputKind.Wheel
            ? [new PadEvent(button.Kind, button.Code, Pressed: false)]
            : [];

    /// <summary>
    /// A whole interaction on one button: down, then up, in the order a finger produces them. The tests use it; the
    /// shell drives <see cref="Press"/> and <see cref="Release"/> from the touch it actually got.
    /// </summary>
    public sealed class Session
    {
        private readonly List<PadButton> _held = [];

        /// <summary>The buttons whose up event is still owed.</summary>
        public IReadOnlyList<PadButton> Held => _held;

        /// <summary>Touch-down (or a tap).</summary>
        /// <param name="button">The button.</param>
        /// <returns>The events to inject.</returns>
        public IReadOnlyList<PadEvent> Down(PadButton button)
        {
            if (button.Hold == PadHold.Hold && !_held.Any(b => b.Id == button.Id))
            {
                _held.Add(button);
            }

            return Press(button);
        }

        /// <summary>Touch-up; a tap or a wheel notch produces nothing here.</summary>
        /// <param name="button">The button.</param>
        /// <returns>The events to inject.</returns>
        public IReadOnlyList<PadEvent> Up(PadButton button)
        {
            _held.RemoveAll(b => b.Id == button.Id);
            return Release(button);
        }

        /// <summary>Releases everything still held (the panel was closed mid-hold: the engine must not stay skipping).</summary>
        /// <returns>The up events, in the order the buttons were pressed.</returns>
        public IReadOnlyList<PadEvent> ReleaseAll()
        {
            List<PadEvent> events = [];
            foreach (PadButton button in _held)
            {
                events.AddRange(Release(button));
            }

            _held.Clear();
            return events;
        }
    }
}
