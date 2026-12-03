using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ome.Platform.Ios;

/// <summary>Where the Documents directory came from, for the one startup line a device report reads.</summary>
public enum DocumentsSource
{
    /// <summary>The <c>--documents=&lt;dir&gt;</c> argument (a headless smoke run).</summary>
    Override,

    /// <summary>Godot's own user data directory (<c>user://</c>), which is the sandbox Documents folder on iOS.</summary>
    UserData,

    /// <summary>Whatever was left when no candidate passed: still a directory the app can write to.</summary>
    Fallback,
}

/// <summary>The chosen Documents directory, its source, and every candidate that was turned down (with the reason).</summary>
/// <param name="Path">The absolute directory to use.</param>
/// <param name="Source">Where it came from.</param>
/// <param name="Rejected">The candidates that were refused, as <c>source: path: reason</c> lines.</param>
public sealed record DocumentsResolution(string Path, DocumentsSource Source, IReadOnlyList<string> Rejected);

/// <summary>
/// Chooses the app's Documents directory, with one rule that matters on iOS: a path inside an <c>*.app</c> bundle is the
/// application itself, never the data folder, and is refused.
/// </summary>
/// <remarks>
/// <para>
/// On iOS, <c>OS.GetSystemDir(Documents)</c> answers with the app bundle (
/// <c>…/Applications/org.openmaid.ome.app</c>), not the sandbox's Documents folder; under LiveContainer the bundle is
/// writable, so a plain <c>Directory.Exists</c> accepts it and the shell then reads and shows the wrong folder (the
/// v0.2.3 device report). Godot's <c>user://</c> is the sandbox Documents folder, so that is the only place the shell looks
/// on iOS.
/// </para>
/// <para>
/// The decision is a pure function of the candidates and an <c>exists</c> probe, so a desktop test can feed it the iOS
/// answers (<c>GetSystemDir</c> pointing at an <c>.app</c> that exists) and prove it is refused. Nothing here creates,
/// moves or deletes anything.
/// </para>
/// </remarks>
public static class DocumentsPathPolicy
{
    /// <summary>Resolves the directory: the override first, then <c>user://</c>, then the platform's own answer.</summary>
    /// <param name="overridePath">The <c>--documents=</c> value, or null.</param>
    /// <param name="userDataPath">Godot's <c>user://</c> directory, or null.</param>
    /// <param name="platformPath">The platform's Documents answer, or null (iOS passes null on purpose).</param>
    /// <param name="exists">Whether a directory exists; a test substitutes its own probe.</param>
    /// <returns>The chosen directory, its source and the rejected candidates.</returns>
    public static DocumentsResolution Resolve(
        string? overridePath,
        string? userDataPath,
        string? platformPath,
        Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);

        var rejected = new List<string>();
        foreach ((string? candidate, DocumentsSource source) in new[]
                 {
                     (overridePath, DocumentsSource.Override),
                     (userDataPath, DocumentsSource.UserData),
                     (platformPath, DocumentsSource.Fallback),
                 })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string? problem = Problem(candidate, exists);
            if (problem is null)
            {
                return new DocumentsResolution(Path.GetFullPath(candidate), source, rejected);
            }

            rejected.Add($"{Token(source)}: {candidate}: {problem}");
        }

        // Nothing passed: keep the user data directory (the engine creates it) so the app still has somewhere to write.
        string last = !string.IsNullOrWhiteSpace(userDataPath) ? userDataPath : platformPath ?? string.Empty;
        return new DocumentsResolution(string.IsNullOrWhiteSpace(last) ? string.Empty : Path.GetFullPath(last),
            DocumentsSource.Fallback, rejected);
    }

    /// <summary>Why a candidate cannot be used, or null when it can.</summary>
    /// <param name="path">The candidate.</param>
    /// <param name="exists">Whether a directory exists.</param>
    /// <returns>A short reason, or null.</returns>
    public static string? Problem(string path, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        if (string.IsNullOrWhiteSpace(path))
        {
            return "empty";
        }

        // Rootedness is judged on what the caller gave us: GetFullPath would happily make a relative path absolute.
        if (!Path.IsPathRooted(path))
        {
            return "not absolute";
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"not a path ({error.GetType().Name})";
        }

        if (IsInsideAppBundle(full))
        {
            return "inside an .app bundle (the application itself, not the data folder)";
        }

        return exists(full) ? null : "does not exist";
    }

    /// <summary>Whether any path segment is an <c>*.app</c> bundle (by segment, so <c>My.appdata</c> does not count).</summary>
    /// <param name="path">The path to inspect.</param>
    /// <returns><c>true</c> for a path inside an app bundle.</returns>
    public static bool IsInsideAppBundle(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.EndsWith(".app", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The token a log line prints for a source: <c>override</c>, <c>user-data</c> or <c>fallback</c>.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The token.</returns>
    public static string Token(DocumentsSource source) => source switch
    {
        DocumentsSource.Override => "override",
        DocumentsSource.UserData => "user-data",
        _ => "fallback",
    };
}
