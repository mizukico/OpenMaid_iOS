namespace Ome.Platform.Ios;

/// <summary>
/// Path rules every part of the port applies, so that no business code builds an absolute sandbox path of its own.
/// </summary>
/// <remarks>
/// The rules are deliberately about iOS's file system rather than about any one host's string helpers:
/// <list type="bullet">
/// <item>Comparison is ordinal: the app container is case-<b>sensitive</b> on iOS (APFS), unlike the Windows installs
/// the game data comes from.</item>
/// <item>A path that is not absolute, or that would leave its root, is refused rather than repaired.</item>
/// <item>Windows drive letters and backslashes are recognised only so that a bad caller can be reported: the layer
/// never produces them.</item>
/// </list>
/// </remarks>
public static class SandboxPathPolicy
{
    /// <summary>The path with <c>.</c> and <c>..</c> resolved and any trailing separator removed.</summary>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or lies below it.</summary>
    public static bool IsWithin(string path, string root)
    {
        string normalizedPath = Normalize(path);
        string normalizedRoot = Normalize(root);
        if (string.Equals(normalizedPath, normalizedRoot, StringComparison.Ordinal)) return true;
        string relative = Path.GetRelativePath(normalizedRoot, normalizedPath);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="relative"/> resolved below <paramref name="root"/>, or a
    /// <see cref="PathTraversalException"/> when it is rooted or climbs out. Importers resolve what they extract
    /// through this, so that an archive's own names cannot write outside the game's folder.
    /// </summary>
    public static string ResolveWithin(string root, string relative, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(relative);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        string normalizedRoot = Normalize(root);
        // An import's names come from archives written on other systems, where a backslash separates as well; a name
        // is read as a path on every host, so "../x" and "..\x" are both refused rather than becoming odd file names.
        string relativePath = relative.Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relativePath))
            throw new PathTraversalException(description, relative, normalizedRoot, "the name is an absolute path");
        string combined = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));
        if (!IsWithin(combined, normalizedRoot))
            throw new PathTraversalException(description, relative, normalizedRoot, "the name leaves the folder");
        return combined;
    }

    /// <summary>
    /// A single path segment taken from a caller (a game id, a profile id): no separator, no <c>..</c>, no drive letter.
    /// </summary>
    public static string RequireSegment(string name, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, parameter);
        if (name is "." or "..")
            throw new ArgumentException($"'{name}' is not a name", parameter);
        if (name.AsSpan().IndexOfAny('/', '\\') >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"'{name}' must be a single path segment", parameter);
        if (LooksLikeWindowsPath(name).IsWindowsPath)
            throw new ArgumentException($"'{name}' is a Windows path, not a name", parameter);
        return name;
    }

    /// <summary>
    /// Whether <paramref name="path"/> carries a Windows-only shape: a drive letter (<c>C:\x</c>, <c>C:x</c>) or a
    /// backslash separator. The platform layer never writes one; a caller that does is porting a desktop assumption.
    /// </summary>
    public static (bool IsWindowsPath, string Reason) LooksLikeWindowsPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Contains('\\', StringComparison.Ordinal))
            return (true, "the path uses a backslash separator");
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
            return (true, "the path begins with a drive letter");
        return (false, "");
    }

    /// <summary>Whether two paths name the same directory, matching case exactly as the app container does.</summary>
    public static bool SamePath(string left, string right)
        => string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
}

/// <summary>A relative name that would write outside the folder it was resolved against.</summary>
public sealed class PathTraversalException(string description, string relative, string root, string reason)
    : Exception($"{description}: '{relative}' cannot be resolved below '{root}': {reason}")
{
    /// <summary>The name that was refused.</summary>
    public string Relative { get; } = relative;

    /// <summary>The folder it was resolved against.</summary>
    public string Root { get; } = root;
}
