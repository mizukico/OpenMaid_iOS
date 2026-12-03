using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The bundle identifier a build can find by itself (#W213): the phone's status page printed a bare <c>unknown</c>, so the
/// rule moved to the platform layer and is proven here with the paths an iOS install actually has — the executable inside
/// <c>…/Applications/&lt;id&gt;.app/</c>, the plist at the bundle root, and the bundle's own name as the fallback.
/// </summary>
public sealed class AppBundlePathTests
{
    private const string IosApplication =
        @"D:\Devices\iPhone17\Data\Application\E0936FB7-1111-2222-3333-444455556666\Applications\org.openmaid.ome.app";

    private const string IosExecutable = IosApplication + @"\ome";

    private const string InfoPlist =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <plist version="1.0">
        <dict>
            <key>CFBundleIdentifier</key>
            <string>org.openmaid.ome</string>
        </dict>
        </plist>
        """;

    [Fact]
    public void TheBundleRootIsFoundFromTheExecutablePath()
    {
        Assert.Equal(IosApplication, AppBundlePath.BundleRoot(IosExecutable));
    }

    [Fact]
    public void TheBundleRootIsFoundFromAnExecutableDeeperInTheBundle()
    {
        string nested = IosApplication + @"\Frameworks\Godot.framework\Godot";
        Assert.Equal(IosApplication, AppBundlePath.BundleRoot(nested));
    }

    [Fact]
    public void ADesktopLayoutHasNoBundle()
    {
        Assert.Null(AppBundlePath.BundleRoot(@"D:\build\bin\Debug\net10.0\ome.exe"));
    }

    [Fact]
    public void TheBundleNameCarriesTheIdentifierWhenThePlistIsMissing()
    {
        // The phone case: the plist could not be read, so the directory name answers (org.openmaid.ome.app → org.openmaid.ome).
        Assert.Equal("org.openmaid.ome", AppBundlePath.FromBundleName(IosApplication));

        string resolved = AppBundlePath.Resolve(
            explicitId: null,
            executable: IosExecutable,
            exists: _ => false,
            readFile: _ => null);
        Assert.Equal("org.openmaid.ome", resolved);
    }

    [Fact]
    public void ThePlistAtTheBundleRootWinsOverTheName()
    {
        string resolved = AppBundlePath.Resolve(
            explicitId: null,
            executable: IosExecutable,
            exists: path => path == IosApplication + @"\Info.plist",
            readFile: _ => InfoPlist);
        Assert.Equal("org.openmaid.ome", resolved);

        // A name that differs from the plist proves which one answered.
        string other = AppBundlePath.Resolve(
            explicitId: null,
            executable: IosApplication.Replace("org.openmaid.ome.app", "renamed.app") + @"\ome",
            exists: path => path.EndsWith(@"renamed.app\Info.plist", StringComparison.OrdinalIgnoreCase),
            readFile: _ => InfoPlist.Replace("org.openmaid.ome", "com.example.real"));
        Assert.Equal("com.example.real", other);
    }

    [Fact]
    public void AnExplicitIdentifierBeatsEverything()
    {
        Assert.Equal("com.example.build", AppBundlePath.Resolve(
            explicitId: "com.example.build",
            executable: IosExecutable,
            exists: _ => true,
            readFile: _ => InfoPlist));
    }

    [Fact]
    public void WithNothingToReadTheAnswerSaysWhatWasMissing()
    {
        string resolved = AppBundlePath.Resolve(
            explicitId: null,
            executable: @"D:\build\bin\Debug\net10.0\ome.exe",
            exists: _ => false,
            readFile: _ => null);
        Assert.Equal(AppBundlePath.Unknown, resolved);
        Assert.Contains("no Info.plist", resolved, StringComparison.Ordinal);
        Assert.NotEqual("unknown", resolved);
    }

    [Fact]
    public void ThePlistIsParsedByKeyOnly()
    {
        Assert.Equal("org.openmaid.ome", AppBundlePath.FromInfoPlist(InfoPlist));
        Assert.Null(AppBundlePath.FromInfoPlist("<plist><dict></dict></plist>"));
        Assert.Null(AppBundlePath.FromInfoPlist(""));
        Assert.Null(AppBundlePath.FromInfoPlist(null));
    }
}
