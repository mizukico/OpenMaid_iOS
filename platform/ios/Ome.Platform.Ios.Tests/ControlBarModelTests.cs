using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The control bar's rules (#W257): the edge a dragged bar snaps to, the placement it writes down and reads back, the
/// three cursor speeds, the four menu items, and what each touch gesture does with mouse mode on and off.
/// </summary>
public sealed class ControlBarModelTests
{
    private static readonly PadRect Safe = new(111f, 0f, 1343f, 696f);

    [Fact]
    public void ADragToTheLeftEdgeSnapsLeft()
    {
        BarPlacement placement = ControlBarModel.Snap(new PadRect(130f, 200f, 56f, 240f), Safe);
        Assert.Equal(BarEdge.Left, placement.Edge);
        // The bar's centre is 320 into the safe area's 696: 0.46 of the way down.
        Assert.Equal(0.46f, placement.Offset, 2);
    }

    [Fact]
    public void ADragToTheRightEdgeSnapsRight()
    {
        BarPlacement placement = ControlBarModel.Snap(new PadRect(1380f, 120f, 56f, 240f), Safe);
        Assert.Equal(BarEdge.Right, placement.Edge);
    }

    [Fact]
    public void ADragToTheTopOrBottomSnapsThere()
    {
        Assert.Equal(BarEdge.Top, ControlBarModel.Snap(new PadRect(700f, 4f, 56f, 240f), Safe).Edge);
        Assert.Equal(BarEdge.Bottom, ControlBarModel.Snap(new PadRect(700f, 600f, 56f, 240f), Safe).Edge);
    }

    [Fact]
    public void ATieGoesToTheRightEdge()
    {
        // Centre exactly in the middle of a square safe area: all four edges are equally far.
        var square = new PadRect(0f, 0f, 1000f, 1000f);
        var bar = new PadRect(472f, 380f, 56f, 240f);
        Assert.Equal(BarEdge.Right, ControlBarModel.Snap(bar, square).Edge);
    }

    [Fact]
    public void TheRectKeepsTheWholeBarInsideTheSafeArea()
    {
        PadRect right = ControlBarModel.Rect(new BarPlacement(BarEdge.Right, 0f), 240f, Safe);
        Assert.Equal(Safe.EndX - ControlBarModel.Thickness, right.X, 2);
        Assert.Equal(Safe.Y, right.Y, 2);

        PadRect bottom = ControlBarModel.Rect(new BarPlacement(BarEdge.Right, 1f), 240f, Safe);
        Assert.Equal(Safe.EndY - 240f, bottom.Y, 2);

        // Offsets outside the edge are clamped, not honoured.
        PadRect clamped = ControlBarModel.Rect(new BarPlacement(BarEdge.Left, 5f), 240f, Safe);
        Assert.Equal(Safe.EndY - 240f, clamped.Y, 2);
    }

    [Fact]
    public void APlacementSurvivesBeingWrittenDownAndReadBack()
    {
        var placement = new BarPlacement(BarEdge.Bottom, 0.42f);
        string text = ControlBarModel.Format(placement);
        Assert.Contains("edge=Bottom", text, StringComparison.Ordinal);
        Assert.Equal(placement, ControlBarModel.Parse(text, BarPlacement.Default));
    }

    [Fact]
    public void NonsenseFallsBackToTheDefaultPlacement()
    {
        Assert.Equal(BarPlacement.Default, ControlBarModel.Parse(null, BarPlacement.Default));
        Assert.Equal(BarPlacement.Default, ControlBarModel.Parse("", BarPlacement.Default));
        Assert.Equal(BarPlacement.Default, ControlBarModel.Parse("edge=Nowhere;offset=x", BarPlacement.Default));
        // A missing half keeps the fallback too.
        Assert.Equal(BarPlacement.Default, ControlBarModel.Parse("edge=Left", BarPlacement.Default));
    }

    [Fact]
    public void TheThreeSpeedStepsScaleThePointer()
    {
        Assert.Equal(0.6f, ControlBarModel.CursorScale(CursorSpeed.Slow), 2);
        Assert.Equal(1.0f, ControlBarModel.CursorScale(CursorSpeed.Normal), 2);
        Assert.Equal(1.6f, ControlBarModel.CursorScale(CursorSpeed.Fast), 2);

        Assert.Equal(CursorSpeed.Normal, ControlBarModel.NextSpeed(CursorSpeed.Slow));
        Assert.Equal(CursorSpeed.Fast, ControlBarModel.NextSpeed(CursorSpeed.Normal));
        Assert.Equal(CursorSpeed.Slow, ControlBarModel.NextSpeed(CursorSpeed.Fast));

        Assert.Equal(CursorSpeed.Fast, ControlBarModel.ParseSpeed("fast"));
        Assert.Equal(CursorSpeed.Normal, ControlBarModel.ParseSpeed("nonsense"));
        Assert.Equal("Fast", ControlBarModel.FormatSpeed(CursorSpeed.Fast));
    }

    [Fact]
    public void TheMenuIsTheFourItemsTheSpecNames()
    {
        Assert.Equal([BarMenuItem.Hide, BarMenuItem.Exit, BarMenuItem.MouseMode, BarMenuItem.Keyboard],
                     ControlBarModel.Menu);
        Assert.Equal(["隐藏控制", "退出游戏", "鼠标模式", "键盘"],
                     ControlBarModel.Menu.Select(ControlBarModel.Label));
    }

    [Fact]
    public void WithMouseModeOffTouchesBelongToTheGame()
    {
        foreach (BarGesture gesture in Enum.GetValues<BarGesture>())
        {
            if (gesture == BarGesture.SwipeDown)
            {
                continue;   // the way back works in both states
            }

            Assert.Equal(BarAction.None, ControlBarModel.Resolve(gesture, mouseMode: false));
        }
    }

    [Fact]
    public void MouseModeMapsTheFiveGestures()
    {
        Assert.Equal(BarAction.LeftClick, ControlBarModel.Resolve(BarGesture.Tap, mouseMode: true));
        Assert.Equal(BarAction.LeftDrag, ControlBarModel.Resolve(BarGesture.Drag, mouseMode: true));
        Assert.Equal(BarAction.LeftDrag, ControlBarModel.Resolve(BarGesture.LongPress, mouseMode: true));
        Assert.Equal(BarAction.RightClick, ControlBarModel.Resolve(BarGesture.TwoFingerTap, mouseMode: true));
        Assert.Equal(BarAction.Scroll, ControlBarModel.Resolve(BarGesture.TwoFingerDrag, mouseMode: true));
    }

    [Fact]
    public void TheSwipeThatRestoresControlsWorksInBothStates()
    {
        Assert.Equal(BarAction.RestoreControls, ControlBarModel.Resolve(BarGesture.SwipeDown, mouseMode: true));
        Assert.Equal(BarAction.RestoreControls, ControlBarModel.Resolve(BarGesture.SwipeDown, mouseMode: false));
        Assert.Empty(ControlBarModel.Events(BarAction.RestoreControls));
        Assert.Empty(ControlBarModel.Events(BarAction.None));
    }

    [Fact]
    public void TheActionEventsAreDownAndUpOrOneNotchEach()
    {
        Assert.Equal(2, ControlBarModel.Events(BarAction.LeftClick).Count);
        Assert.Equal(["left", "left"], ControlBarModel.Events(BarAction.LeftClick).Select(e => e.Code));
        Assert.Equal([true, false], ControlBarModel.Events(BarAction.LeftClick).Select(e => e.Pressed));

        Assert.Equal(2, ControlBarModel.Events(BarAction.RightClick).Count);
        Assert.Equal(2, ControlBarModel.Events(BarAction.LeftDrag).Count);

        Assert.Equal(3, ControlBarModel.Events(BarAction.Scroll, notches: 3).Count);
        Assert.All(ControlBarModel.Events(BarAction.Scroll, notches: 3),
                   e => Assert.Equal("wheel-down", e.Code));
        Assert.All(ControlBarModel.Events(BarAction.Scroll, notches: -2),
                   e => Assert.Equal("wheel-up", e.Code));
    }

    [Fact]
    public void ABarInTheDialogueBandIsLiftedAboveIt()
    {
        var band = new PadRect(0f, 487f, 1343f, 209f);
        var bar = new PadRect(500f, 620f, 360f, 56f);
        PadRect lifted = ControlBarModel.LiftAboveBand(bar, band, Safe);
        // Two units of air: floats that "just touch" show up on a device as a covered row.
        Assert.Equal(band.Y - bar.Height - 2f, lifted.Y, 2);
        Assert.False(lifted.Intersects(band));

        // A bar that already clears the band is left where it is.
        var clear = new PadRect(1200f, 100f, 56f, 240f);
        Assert.Equal(clear, ControlBarModel.LiftAboveBand(clear, band, Safe));
    }

    [Fact]
    public void ARectKnowsWhenItIsInsideAndWhenItOverlaps()
    {
        Assert.True(new PadRect(120f, 10f, 40f, 40f).Inside(Safe));
        Assert.False(new PadRect(100f, 10f, 40f, 40f).Inside(Safe));
        Assert.True(new PadRect(120f, 10f, 40f, 40f).Intersects(new PadRect(150f, 30f, 40f, 40f)));
        // Touching edges are not an overlap.
        Assert.False(new PadRect(120f, 10f, 40f, 40f).Intersects(new PadRect(160f, 10f, 40f, 40f)));
    }
}
