using System.Runtime.CompilerServices;

namespace Ome.Engine.Ios.Tests;

/// <summary>
/// The few paths these tests read besides the compiled patched files. They come from this file's own location, so they
/// are the checkout's real ones on every host (Windows, Linux, macOS) without an environment variable to forget.
/// </summary>
internal static class RepositoryPaths
{
    /// <summary>This test project's folder: <c>platform/ios/Ome.Engine.Ios.Tests</c>.</summary>
    public static string TestProject => DirectoryOf();

    /// <summary>The platform layer's folder: <c>platform/ios</c>.</summary>
    public static string PlatformIos => Path.GetFullPath(Path.Combine(TestProject, ".."));

    /// <summary>The repository root, the folder that holds <c>upstream/</c> and <c>platform/</c>.</summary>
    public static string Root => Path.GetFullPath(Path.Combine(PlatformIos, "..", ".."));

    /// <summary>The upstream checkout as a submodule: <c>upstream/</c>.</summary>
    public static string Upstream => Path.Combine(Root, "upstream");

    /// <summary>The iOS native wiring the game project imports.</summary>
    public static string NativeProps => Path.Combine(PlatformIos, "Ome.Ios.Native.props");

    /// <summary>The patched FFmpeg binding, read as text for its declared entry points.</summary>
    public static string FfmpegMovieNative =>
        Path.Combine(Upstream, "engine", "Ome.Engine.Frontend", "FfmpegMovieNative.cs");

    private static string DirectoryOf([CallerFilePath] string path = "")
    {
        string? directory = Path.GetDirectoryName(path);
        if (directory is null || !Directory.Exists(directory))
            throw new InvalidOperationException($"the test project's folder could not be resolved from '{path}'");
        return directory;
    }
}
