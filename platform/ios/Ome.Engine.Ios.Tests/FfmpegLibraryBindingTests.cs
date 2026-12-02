namespace Ome.Engine.Ios.Tests;

/// <summary>
/// Blocker 3, the binding half: on iOS the shim is linked into the app's image, so the binding opens no file and searches
/// no directory; on the desktop nothing changes. These are the decisions <see cref="FfmpegMovieNative"/> delegates to.
/// </summary>
public class FfmpegLibraryBindingTests
{
    [Fact]
    public void AStaticallyLinkedShimIsTheMainImageCase()
        => Assert.Equal(FfmpegLibraryBinding.StaticInMainImage, FfmpegLibraryBindingPlan.Choose(true));

    [Fact]
    public void EveryOtherBuildStillLooksForASeparateFile()
        => Assert.Equal(FfmpegLibraryBinding.SeparateFile, FfmpegLibraryBindingPlan.Choose(false));

    [Fact]
    public void TheLibraryNameIsTheOneTheDirectPInvokeEntryUses()
        => Assert.Equal("ome_movie_ffmpeg", FfmpegLibraryBindingPlan.LibraryName);

    [Theory]
    [InlineData(true, false, "ome_movie_ffmpeg.dll")]
    [InlineData(false, true, "libome_movie_ffmpeg.dylib")]
    [InlineData(false, false, "libome_movie_ffmpeg.so")]
    public void TheSharedLibraryNameFollowsThePlatform(bool isWindows, bool isMacOS, string expected)
        => Assert.Equal(expected, FfmpegLibraryBindingPlan.FileNameFor(isWindows, isMacOS));

    [Fact]
    public void TheCandidatesKeepUpstreamsOrder()
    {
        IReadOnlyList<string> candidates = FfmpegLibraryBindingPlan.Candidates(
            configuredDirectory: Path.Combine("override"),
            baseDirectory: Path.Combine("game", "data"),
            ownLibraryDirectory: Path.Combine("engine", "library"),
            runtimeIdentifier: "linux-arm64",
            fileName: "libome_movie_ffmpeg.so");

        Assert.Equal(
        [
            Path.Combine("override", "libome_movie_ffmpeg.so"),
            Path.Combine("game", "data", "libome_movie_ffmpeg.so"),
            Path.Combine("engine", "library", "libome_movie_ffmpeg.so"),
            Path.Combine("game", "data", "runtimes", "linux-arm64", "native", "libome_movie_ffmpeg.so"),
        ], candidates);
    }

    [Fact]
    public void AnUnknownDirectoryIsLeftOutRatherThanBecomingAnEmptyPathSegment()
    {
        IReadOnlyList<string> candidates = FfmpegLibraryBindingPlan.Candidates(
            configuredDirectory: null,
            baseDirectory: Path.Combine("game", "data"),
            ownLibraryDirectory: null,
            runtimeIdentifier: "osx-arm64",
            fileName: "libome_movie_ffmpeg.dylib");

        // A JIT run has no separate library folder (OwnLibrary is null); the list must not contain a bare file name.
        Assert.Equal(2, candidates.Count);
        Assert.All(candidates, candidate => Assert.True(Path.IsPathRooted(candidate) || candidate.Contains('\\')
                                            || candidate.Contains('/')));
        Assert.DoesNotContain(candidates, candidate => candidate == "libome_movie_ffmpeg.dylib");
    }

    [Fact]
    public void TheBaseDirectoryIsStillTheFirstPlaceAFileIsLookedFor()
    {
        // Godot's data folder holds the shim's dylib/so beside the engine library on the desktop; that is unchanged.
        IReadOnlyList<string> candidates = FfmpegLibraryBindingPlan.Candidates(
            null, Path.Combine("game", "data"), null, "win-x64", "ome_movie_ffmpeg.dll");
        Assert.Equal(Path.Combine("game", "data", "ome_movie_ffmpeg.dll"), candidates[0]);
    }

    [Theory]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    [InlineData("osx-arm64")]
    [InlineData("win-x64")]
    public void EveryDesktopRidStillHasAReservedIdentifier(string rid)
    {
        string computed = FfmpegLibraryBindingPlan.RuntimeIdentifierFor(
            isWindows: rid.StartsWith("win", StringComparison.Ordinal),
            isMacOS: rid.StartsWith("osx", StringComparison.Ordinal),
            rid.EndsWith("arm64", StringComparison.Ordinal) ? System.Runtime.InteropServices.Architecture.Arm64
                                                            : System.Runtime.InteropServices.Architecture.X64);
        Assert.Equal(rid, computed);
    }

    [Fact]
    public void ACombinationWithoutARidIsRefusedRatherThanGuessed()
        => Assert.Throws<PlatformNotSupportedException>(() => FfmpegLibraryBindingPlan.RuntimeIdentifierFor(
            isWindows: false, isMacOS: false, System.Runtime.InteropServices.Architecture.Wasm));
}
