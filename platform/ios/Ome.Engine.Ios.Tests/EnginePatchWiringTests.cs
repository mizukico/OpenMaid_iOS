namespace Ome.Engine.Ios.Tests;

/// <summary>
/// Blocker 2, the call sites: the front end must ask the capability questions rather than run window-only work and hope.
/// A Godot dependency keeps <c>Main.ScreenMode.cs</c> out of a host test build, so this reads the patched file: it is the
/// one place that records which window steps the port still performs on a device with a single screen.
/// </summary>
public class EnginePatchWiringTests
{
    private static string ScreenModeSource => File.ReadAllText(
        Path.Combine(RepositoryPaths.Upstream, "godot", "Main.ScreenMode.cs"));

    [Fact]
    public void TheFrontEndReportsItsWindowCapabilities()
    {
        string source = ScreenModeSource;
        Assert.Contains("bool IWindowDevice.SupportsWindowedMode => !OperatingSystem.IsIOS();", source);
        Assert.Contains("bool IWindowDevice.SupportsMenuChrome => !OperatingSystem.IsIOS();", source);
    }

    [Fact]
    public void AKeptPositionNeedsAWindow()
    {
        string source = ScreenModeSource;
        Assert.Contains("WindowDeviceCapabilities.KeepsWindowPosition(this)", source);
    }

    [Fact]
    public void TheMenuChromeNeedsAWindow()
        => Assert.Contains("WindowDeviceCapabilities.CreatesWindowChrome(this)", ScreenModeSource);

    [Fact]
    public void SizingAWindowNeedsAWindow()
    {
        string source = ScreenModeSource;
        // The shell's own display:ScreenMode setting is overruled where there is no window ...
        Assert.Contains(
            "private bool Windowed => WindowDeviceCapabilities.SizesWindow(this) && (_shell?.Windowed ?? true);", source);
        // ... and the two operations that must not reach a display server without one are gated.
        Assert.Contains("if (!WindowDeviceCapabilities.SizesWindow(this)) return;", source);
        Assert.Contains("if (WindowDeviceCapabilities.SizesWindow(this))", source);
    }
}
