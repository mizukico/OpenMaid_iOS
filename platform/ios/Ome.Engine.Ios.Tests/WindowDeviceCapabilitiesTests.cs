using Ome.Engine.Devices;

namespace Ome.Engine.Ios.Tests;

/// <summary>
/// Blocker 2: a platform with one screen says so once, and the front end asks these questions instead of running
/// window-only work. The defaulted interface members keep every existing device source-compatible.
/// </summary>
public class WindowDeviceCapabilitiesTests
{
    /// <summary>A desktop window: nothing overridden, like the front end before this change.</summary>
    private sealed class DesktopWindow : IWindowDevice
    {
        public bool ScreenModeShown { get; private set; }
        public void ShowScreenMode(bool windowed) => ScreenModeShown = true;
    }

    /// <summary>What Main reports on iOS: one screen, no window, no chrome of the port's own.</summary>
    private sealed class PhoneWindow : IWindowDevice
    {
        public void ShowScreenMode(bool windowed) { }
        public bool SupportsWindowedMode => false;
        public bool SupportsMenuChrome => false;
    }

    /// <summary>A platform with windows but whose chrome is the system's.</summary>
    private sealed class ChromelessWindow : IWindowDevice
    {
        public void ShowScreenMode(bool windowed) { }
        public bool SupportsMenuChrome => false;
    }

    [Fact]
    public void ADeviceThatOverridesNothingStillHasWindows()
    {
        IWindowDevice desktop = new DesktopWindow();
        Assert.True(desktop.SupportsWindowedMode);
        Assert.True(desktop.SupportsMenuChrome);
    }

    [Fact]
    public void APhoneKeepsNoPositionCreatesNoChromeAndSizesNoWindow()
    {
        var phone = new PhoneWindow();
        Assert.False(WindowDeviceCapabilities.KeepsWindowPosition(phone));
        Assert.False(WindowDeviceCapabilities.CreatesWindowChrome(phone));
        Assert.False(WindowDeviceCapabilities.SizesWindow(phone));
    }

    [Fact]
    public void AWindowWithoutThePortsChromeStillKeepsItsPosition()
    {
        var chromeless = new ChromelessWindow();
        Assert.True(WindowDeviceCapabilities.KeepsWindowPosition(chromeless));
        Assert.False(WindowDeviceCapabilities.CreatesWindowChrome(chromeless));
        Assert.True(WindowDeviceCapabilities.SizesWindow(chromeless));
    }

    [Fact]
    public void TheDesktopAnswersAreUnchanged()
    {
        var desktop = new DesktopWindow();
        Assert.True(WindowDeviceCapabilities.KeepsWindowPosition(desktop));
        Assert.True(WindowDeviceCapabilities.CreatesWindowChrome(desktop));
        Assert.True(WindowDeviceCapabilities.SizesWindow(desktop));
    }

    [Fact]
    public void ANullDeviceIsRefusedRatherThanAnswered()
    {
        Assert.Throws<ArgumentNullException>(() => WindowDeviceCapabilities.KeepsWindowPosition(null!));
        Assert.Throws<ArgumentNullException>(() => WindowDeviceCapabilities.CreatesWindowChrome(null!));
        Assert.Throws<ArgumentNullException>(() => WindowDeviceCapabilities.SizesWindow(null!));
    }
}
