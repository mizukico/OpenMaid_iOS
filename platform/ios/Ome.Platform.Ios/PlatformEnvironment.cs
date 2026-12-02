namespace Ome.Platform.Ios;

/// <summary>
/// The directories iOS gives this app, before OpenMaid's own layout is applied to them.
/// </summary>
/// <remarks>
/// An iOS app owns one data container, and its <c>HOME</c> environment variable names it; the platform layer reads the
/// container from there instead of asking the host (Godot) for a sandbox path, so that one place decides where the
/// app writes. The record is the seam that lets the rest of the layer be exercised on a Windows development host: a
/// test passes a temporary directory as the container and the same rules run.
/// </remarks>
public sealed record PlatformEnvironment
{
    /// <param name="homeDirectory">The app's data container; iOS sets it in <c>HOME</c>.</param>
    /// <param name="temporaryDirectory">The directory the system may purge; iOS sets it in <c>TMPDIR</c>.</param>
    /// <param name="bundleDirectory">The read-only install location (Godot's <c>res://</c>), when the host knows it.</param>
    public PlatformEnvironment(string homeDirectory, string temporaryDirectory, string? bundleDirectory = null)
    {
        HomeDirectory = RequireAbsolute(homeDirectory, nameof(homeDirectory));
        TemporaryDirectory = RequireAbsolute(temporaryDirectory, nameof(temporaryDirectory));
        BundleDirectory = bundleDirectory is null ? null : RequireAbsolute(bundleDirectory, nameof(bundleDirectory));
    }

    /// <summary>The app's data container, <c>$HOME</c> on iOS.</summary>
    public string HomeDirectory { get; }

    /// <summary>The directory the system may purge at any time.</summary>
    public string TemporaryDirectory { get; }

    /// <summary>The read-only place the app was installed to, when the host can name it. Nothing is ever written here:
    /// an iOS bundle is signed and read-only.</summary>
    public string? BundleDirectory { get; }

    /// <summary>
    /// The environment of the running process. On iOS <c>HOME</c> names the data container; on a development host the
    /// user profile stands in for it, which keeps the same code path exercisable outside a device.
    /// </summary>
    public static PlatformEnvironment FromCurrentProcess()
    {
        string home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } fromShell
            ? fromShell
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new PlatformEnvironment(home, Path.GetTempPath(), AppContext.BaseDirectory);
    }

    private static string RequireAbsolute(string path, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameter);
        // iOS hands out absolute containers only. A relative one would resolve against the current working directory,
        // which an iOS app does not have in any meaningful sense, so it is refused rather than guessed at.
        if (!Path.IsPathRooted(path))
            throw new ArgumentException($"'{path}' is not an absolute directory", parameter);
        return SandboxPathPolicy.Normalize(path);
    }
}
