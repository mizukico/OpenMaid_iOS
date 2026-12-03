using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// Choosing the Documents directory (#W209): the sandbox folder only. On iOS, <c>OS.GetSystemDir(Documents)</c> answers
/// with the app bundle — which exists and is writable under LiveContainer, so a plain existence check accepted it and the
/// shell read the wrong folder (the v0.2.3 device bug). The iOS case is fed here exactly as the device answers it.
/// </summary>
public sealed class DocumentsPathPolicyTests
{
    private const string IosUserData =
        "/private/var/mobile/Containers/Data/Application/6F1E4D2A-1111-2222-3333-444455556666/Documents";

    private const string IosBundle =
        "/private/var/mobile/Containers/Data/Application/6F1E4D2A-1111-2222-3333-444455556666/Applications/org.openmaid.ome.app";

    /// <summary>An existence probe over the given paths; the policy asks with a full path, so both sides are normalised.</summary>
    private static Func<string, bool> Exists(params string[] paths) =>
        path => paths.Any(candidate =>
            string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(path), StringComparison.Ordinal));

    [Fact]
    public void OnIosTheAppBundleIsRefusedAndUserDataIsUsed()
    {
        // Exactly what the device answers: GetSystemDir(Documents) = the .app (it exists), user:// = the sandbox Documents.
        DocumentsResolution resolution = DocumentsPathPolicy.Resolve(
            overridePath: null,
            userDataPath: IosUserData,
            platformPath: IosBundle,
            exists: Exists(IosUserData, IosBundle));

        Assert.Equal(DocumentsSource.UserData, resolution.Source);
        // The policy returns a full path; on this host that normalises the POSIX root, so compare full paths.
        Assert.Equal(Path.GetFullPath(IosUserData), resolution.Path);
        Assert.NotEqual(IosBundle, resolution.Path);
        Assert.DoesNotContain(".app", resolution.Path, StringComparison.OrdinalIgnoreCase);
        // The candidates are tried in order, so user:// is accepted before the bundle is even consulted.
        Assert.Empty(resolution.Rejected);
    }

    [Fact]
    public void AnOverrideWinsWhenItIsARealDirectory()
    {
        string overridePath = Path.Combine(Path.GetTempPath(), "ome-docs-override");

        DocumentsResolution resolution = DocumentsPathPolicy.Resolve(
            overridePath, IosUserData, platformPath: null, exists: path => path == overridePath);

        Assert.Equal(DocumentsSource.Override, resolution.Source);
        Assert.Equal(Path.GetFullPath(overridePath), resolution.Path);
    }

    [Fact]
    public void AnOverrideInsideAnAppBundleIsRefused()
    {
        string bundledOverride = IosBundle + "/Documents";

        DocumentsResolution resolution = DocumentsPathPolicy.Resolve(
            bundledOverride, IosUserData, platformPath: null, exists: Exists(bundledOverride, IosUserData));

        Assert.Equal(DocumentsSource.UserData, resolution.Source);
        Assert.Contains(resolution.Rejected, line => line.StartsWith("override:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/private/var/x/My.appdata/Documents", false)]   // a directory whose name merely starts with .app…
    [InlineData("/private/var/x/My.app/Documents", true)]
    [InlineData("/private/var/x/My.app", true)]                  // …the bundle segment itself…
    [InlineData("/private/var/x/Documents", false)]
    [InlineData("relative/Documents", false)]                    // not a segment at all
    public void TheAppBundleTestIsByPathSegment(string path, bool inside)
        => Assert.Equal(inside, DocumentsPathPolicy.IsInsideAppBundle(path));

    [Fact]
    public void TheCandidateProblemNamesWhyItWasRefused()
    {
        Assert.Equal("empty", DocumentsPathPolicy.Problem(" ", _ => true));
        Assert.Contains("not absolute", DocumentsPathPolicy.Problem("relative/Documents", _ => true));
        Assert.Contains(".app bundle", DocumentsPathPolicy.Problem(IosBundle, _ => true));
        Assert.Equal("does not exist", DocumentsPathPolicy.Problem("/missing/dir", _ => false));
        Assert.Null(DocumentsPathPolicy.Problem(IosUserData, Exists(IosUserData)));
    }

    [Fact]
    public void NothingUsableStillReturnsAWriteableCandidateAsFallback()
    {
        DocumentsResolution resolution = DocumentsPathPolicy.Resolve(
            overridePath: "/missing/override",
            userDataPath: "/missing/user-data",
            platformPath: IosBundle,
            exists: Exists(IosBundle));      // only the bundle "exists", and it must never be chosen

        Assert.Equal(DocumentsSource.Fallback, resolution.Source);
        Assert.Equal(Path.GetFullPath("/missing/user-data"), resolution.Path);
        Assert.DoesNotContain(".app", resolution.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheSourceTokensAreTheOnesTheLogPrints()
    {
        Assert.Equal("override", DocumentsPathPolicy.Token(DocumentsSource.Override));
        Assert.Equal("user-data", DocumentsPathPolicy.Token(DocumentsSource.UserData));
        Assert.Equal("fallback", DocumentsPathPolicy.Token(DocumentsSource.Fallback));
    }
}
