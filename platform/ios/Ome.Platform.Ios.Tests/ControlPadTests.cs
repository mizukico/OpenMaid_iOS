using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The on-screen control pad's table and event sequences (#W248). The panel is only worth shipping if a press produces
/// exactly the events the engine consumes: one down and one up for a tap, a held down for skip and the arrows, one wheel
/// notch for a scroll — and no up for a notch that does not have one.
/// </summary>
public sealed class ControlPadTests
{
    [Fact]
    public void EveryButtonHasAUniqueId()
    {
        var ids = ControlPadLayout.Buttons.Select(b => b.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
    }

    [Fact]
    public void TheKeyPageCarriesWhatAPhoneCannotPress()
    {
        string[] required = ["escape", "ctrl", "enter", "space", "right", "wheel-up", "wheel-down", "tab",
                             "up", "down", "left", "right-arrow"];
        var page = ControlPadLayout.Page(PadPage.Keys).Select(b => b.Id).ToList();
        foreach (string id in required)
        {
            Assert.Contains(id, page);
        }
    }

    [Fact]
    public void AKeyTapIsOneDownAndOneUp()
    {
        PadButton escape = ControlPadLayout.Find("escape")!.Value;
        IReadOnlyList<PadEvent> events = ControlPadLayout.Press(escape);

        Assert.Equal(2, events.Count);
        Assert.Equal(new PadEvent(PadInputKind.Key, "Escape", Pressed: true), events[0]);
        Assert.Equal(new PadEvent(PadInputKind.Key, "Escape", Pressed: false), events[1]);
        // A tap owes nothing on release: the up was already sent.
        Assert.Empty(ControlPadLayout.Release(escape));
    }

    [Fact]
    public void AKeyHoldStaysDownUntilTheFingerLifts()
    {
        PadButton ctrl = ControlPadLayout.Find("ctrl")!.Value;
        IReadOnlyList<PadEvent> down = ControlPadLayout.Press(ctrl);
        Assert.Equal([new PadEvent(PadInputKind.Key, "Ctrl", Pressed: true)], down);

        IReadOnlyList<PadEvent> up = ControlPadLayout.Release(ctrl);
        Assert.Equal([new PadEvent(PadInputKind.Key, "Ctrl", Pressed: false)], up);
    }

    [Fact]
    public void TheArrowsAreHeldLikeCtrl()
    {
        foreach (string id in new[] { "up", "down", "left", "right-arrow" })
        {
            PadButton button = ControlPadLayout.Find(id)!.Value;
            Assert.Equal(PadHold.Hold, button.Hold);
            Assert.Single(ControlPadLayout.Press(button));
            Assert.Single(ControlPadLayout.Release(button));
        }
    }

    [Fact]
    public void AWheelNotchIsOneEventAndNoRelease()
    {
        PadButton up = ControlPadLayout.Find("wheel-up")!.Value;
        Assert.Equal([new PadEvent(PadInputKind.Wheel, "wheel-up", Pressed: true)], ControlPadLayout.Press(up));
        Assert.Empty(ControlPadLayout.Release(up));

        PadButton down = ControlPadLayout.Find("wheel-down")!.Value;
        Assert.Equal([new PadEvent(PadInputKind.Wheel, "wheel-down", Pressed: true)], ControlPadLayout.Press(down));
    }

    [Fact]
    public void TheRightMouseButtonIsDownAndUp()
    {
        PadButton right = ControlPadLayout.Find("right")!.Value;
        Assert.Equal(PadInputKind.MouseButton, right.Kind);
        IReadOnlyList<PadEvent> events = ControlPadLayout.Press(right);
        Assert.Equal(2, events.Count);
        Assert.True(events[0].Pressed);
        Assert.False(events[1].Pressed);
        Assert.Equal("right", events[0].Code);
    }

    [Fact]
    public void TheTextPageHasWhatANameFieldNeeds()
    {
        var text = ControlPadLayout.Page(PadPage.Text);
        foreach (string code in new[] { "A", "Z", "0", "9", ".", "-", "_", "@", "Backspace", "Enter", "Space" })
        {
            Assert.Contains(text, b => b.Code == code);
        }

        Assert.All(text, b => Assert.Equal(PadInputKind.Key, b.Kind));
    }

    [Fact]
    public void ASessionKeepsOneHoldAndReleasesIt()
    {
        var session = new ControlPadLayout.Session();
        PadButton ctrl = ControlPadLayout.Find("ctrl")!.Value;

        Assert.Single(session.Down(ctrl));
        // A second down of the same held key must not queue a second up.
        Assert.Single(session.Down(ctrl));
        Assert.Single(session.Held);

        Assert.Equal([new PadEvent(PadInputKind.Key, "Ctrl", Pressed: false)], session.Up(ctrl));
        Assert.Empty(session.Held);
    }

    [Fact]
    public void ClosingThePanelReleasesEverythingHeld()
    {
        var session = new ControlPadLayout.Session();
        PadButton ctrl = ControlPadLayout.Find("ctrl")!.Value;
        PadButton down = ControlPadLayout.Find("down")!.Value;
        PadButton escape = ControlPadLayout.Find("escape")!.Value;

        session.Down(ctrl);
        session.Down(down);
        session.Down(escape);           // a tap: already up, must not appear again

        IReadOnlyList<PadEvent> released = session.ReleaseAll();
        Assert.Equal(2, released.Count);
        Assert.All(released, e => Assert.False(e.Pressed));
        Assert.Equal(["Ctrl", "Down"], released.Select(e => e.Code));
        Assert.Empty(session.Held);
    }

    [Fact]
    public void NoButtonInjectsAFakeKey()
    {
        // Every key code must be a Godot Key name the engine's translator knows (letters, digits, the named keys), or a
        // single character for the text page. A typo would otherwise be a button that does nothing.
        foreach (PadButton button in ControlPadLayout.Buttons.Where(b => b.Kind == PadInputKind.Key))
        {
            bool singleChar = button.Code.Length == 1;
            Assert.True(singleChar || char.IsUpper(button.Code[0]), $"{button.Id}: {button.Code}");
            Assert.DoesNotContain(' ', button.Code);
        }
    }
}
