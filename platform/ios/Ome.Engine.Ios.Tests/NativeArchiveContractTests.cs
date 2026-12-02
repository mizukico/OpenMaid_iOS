namespace Ome.Engine.Ios.Tests;

/// <summary>
/// Blocker 3, the link contract: what the build side must hand the linker, and what the engine must declare, are the same
/// nine entry points over the same six archives in the same order. Both sides are read here, so a rename on either one
/// fails a test instead of a device run.
/// </summary>
public class NativeArchiveContractTests
{
    /// <summary>The ABI version 4 shim's exports, in the order the managed side declares them.</summary>
    private static readonly string[] ExpectedEntryPoints =
    [
        "ome_sound_decode",
        "ome_sound_free",
        "ome_movie_abi_version",
        "ome_movie_open",
        "ome_movie_decode_video",
        "ome_movie_seek",
        "ome_movie_decode_audio",
        "ome_movie_last_error",
        "ome_movie_close",
    ];

    /// <summary>The archives in link order: the shim, then the five FFmpeg archives it calls into.</summary>
    private static readonly string[] ExpectedArchives =
    [
        "libome_movie_ffmpeg.a",
        "libavformat.a",
        "libavcodec.a",
        "libswscale.a",
        "libswresample.a",
        "libavutil.a",
    ];

    [Fact]
    public void TheNativePropsDeclaresTheShimAsADirectPInvoke()
    {
        string props = File.ReadAllText(RepositoryPaths.NativeProps);
        var (directPInvokes, _) = ReadItems(props, "DirectPInvoke");
        Assert.Equal(["ome_movie_ffmpeg"], directPInvokes);
    }

    [Fact]
    public void TheNativePropsLinksTheSixArchivesInOrder()
    {
        var (_, nativeLibraries) = ReadItems(File.ReadAllText(RepositoryPaths.NativeProps), "NativeLibrary");
        Assert.Equal(ExpectedArchives, nativeLibraries);
    }

    [Fact]
    public void TheGameProjectImportsTheNativePropsOnIos()
    {
        string project = File.ReadAllText(Path.Combine(RepositoryPaths.Upstream, "godot", "OME.csproj"));
        Assert.Contains("Ome.Ios.Native.props", project);
        Assert.Contains("GodotTargetPlatform)' == 'ios'", project);
    }

    [Fact]
    public void TheManagedSideDeclaresExactlyTheNineEntryPoints()
    {
        var declared = ReadEntryPoints();
        Assert.Equal(ExpectedEntryPoints.Order(), declared.Order());
    }

    [Fact]
    public void TheEngineDefinesTheStaticBranchOnIosAndTheBindingReadsIt()
    {
        string project = File.ReadAllText(Path.Combine(
            RepositoryPaths.Upstream, "engine", "Ome.Engine.Frontend", "Ome.Engine.Frontend.csproj"));
        Assert.Contains("OME_IOS_STATIC_NATIVE", project);
        Assert.Contains("GodotTargetPlatform)' == 'ios'", project);

        string binding = File.ReadAllText(RepositoryPaths.FfmpegMovieNative);
        Assert.Contains("#if OME_IOS_STATIC_NATIVE", binding);
        Assert.Contains("FfmpegLibraryBindingPlan.Choose(ShimLinkedIntoMainImage)", binding);
    }

    [Fact]
    public void TheIosBranchInstallsNoFileSearchingResolver()
    {
        // The line that opens a file must sit after the early return that the static case takes.
        string binding = File.ReadAllText(RepositoryPaths.FfmpegMovieNative);
        int earlyReturn = binding.IndexOf(
            "FfmpegLibraryBindingPlan.Choose(ShimLinkedIntoMainImage) == FfmpegLibraryBinding.StaticInMainImage) return;",
            StringComparison.Ordinal);
        int resolverInstall = binding.IndexOf("SetDllImportResolver", StringComparison.Ordinal);
        Assert.True(earlyReturn > 0, "the static branch's early return is missing from FfmpegMovieNative");
        Assert.True(resolverInstall > earlyReturn, "the resolver is installed before the static branch returns");
    }

    [Fact]
    public void TheShimArchiveNameMatchesTheLibraryTheCodeDeclares()
    {
        Assert.Equal("lib" + FfmpegLibraryBindingPlan.LibraryName + ".a", ExpectedArchives[0]);
    }

    /// <summary>The item includes, with an MSBuild property prefix stripped off each one.</summary>
    private static (string[] DirectPInvoke, string[] NativeLibrary) ReadItems(string props, string item)
    {
        var values = System.Text.RegularExpressions.Regex
            .Matches(props, $@"<{item}\s+Include=""([^""]+)""")
            .Select(match => StripPropertyPrefix(match.Groups[1].Value))
            .ToArray();
        return item == "DirectPInvoke"
            ? (values, Array.Empty<string>())
            : (Array.Empty<string>(), values.Select(Path.GetFileName).OfType<string>().ToArray());
    }

    private static string StripPropertyPrefix(string include)
    {
        int close = include.IndexOf(')');
        return include.StartsWith("$(", StringComparison.Ordinal) && close >= 0 ? include[(close + 1)..] : include;
    }

    private static string[] ReadEntryPoints()
        => System.Text.RegularExpressions.Regex
            .Matches(File.ReadAllText(RepositoryPaths.FfmpegMovieNative), @"EntryPoint = ""([^""]+)""")
            .Select(match => match.Groups[1].Value)
            .ToArray();
}
