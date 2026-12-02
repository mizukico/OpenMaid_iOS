namespace Ome.Engine.Ios.Tests;

/// <summary>
/// Blocker 1, the lookup half: which platform gets which way of naming the library an AOT image lives in. The iOS
/// answer is "no lookup", and that is what keeps glibc's <c>dladdr</c> import from ever running on a device.
/// </summary>
public class NativeImageLocationTests
{
    [Theory]
    [InlineData(true, true, false, "None")]           // JIT on Windows: code lies in no library
    [InlineData(true, false, false, "None")]          // JIT on Linux
    [InlineData(false, true, false, "WindowsModule")] // AOT on Windows
    [InlineData(false, false, false, "UnixDlAddr")]   // AOT on Linux: unchanged from upstream
    [InlineData(false, false, true, "None")]          // AOT on iOS: no libdl, no separate library
    [InlineData(false, true, true, "None")]           // the Apple fact wins over the Windows one
    [InlineData(true, false, true, "None")]           // and over the JIT one
    public void TheLookupFollowsThesePlatformFacts(bool dynamicCodeSupported, bool isWindows, bool isAppleMobile,
                                                   string expected)
        => Assert.Equal(Enum.Parse<NativeLibraryLookup>(expected),
                        NativeImageLocation.Choose(dynamicCodeSupported, isWindows, isAppleMobile));

    [Fact]
    public void ThisDevelopmentHostIsNotAppleMobile()
    {
        bool appleMobile = OperatingSystem.IsIOS() || OperatingSystem.IsTvOS() || OperatingSystem.IsWatchOS();
        Assert.Equal(appleMobile, NativeImageLocation.IsAppleMobile());
    }

    [Fact]
    public void MacOsIsLeftOutOnPurpose()
    {
        // The engine is not shipped on macOS, and its dladdr would need libSystem rather than libdl: a different change.
        // The predicate must not silently grow a macOS branch.
        Assert.DoesNotContain("IsMacOS", File.ReadAllText(Path.Combine(
            RepositoryPaths.Upstream, "engine", "Ome.Engine.Frontend", "NativeImageLocation.cs")));
    }
}
