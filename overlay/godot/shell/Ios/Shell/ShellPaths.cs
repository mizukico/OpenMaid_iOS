using System;
using System.IO;
using System.Linq;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>Where the shell's screens find the app's Documents directory (one place, one fallback).</summary>
internal static class ShellPaths
{
    /// <summary>The command-line override a headless smoke run uses: <c>--documents=&lt;dir&gt;</c>.</summary>
    public const string DocumentsFlag = "--documents=";

    private static string? _documents;

    /// <summary>
    /// The app's Documents directory, resolved once: <c>--documents=</c>, then Godot's <c>user://</c> (the sandbox Documents
    /// folder on iOS), then the platform's own answer where that is meaningful. A path inside an <c>*.app</c> bundle is
    /// refused — on iOS <c>OS.GetSystemDir(Documents)</c> answers with the application bundle, and reading that was the
    /// v0.2.3 device bug.
    /// </summary>
    public static string DocumentsDirectory()
    {
        if (_documents is not null)
        {
            return _documents;
        }

        string? overridePath = FlagValue(DocumentsFlag);
        string? userData = SafePath(OS.GetUserDataDir) ?? SafePath(() => ProjectSettings.GlobalizePath("user://"));
        // Never ask the platform on iOS: its answer is the .app bundle. A desktop host still has a real Documents folder.
        string? platformPath = string.Equals(OS.GetName(), "iOS", StringComparison.OrdinalIgnoreCase)
            ? null
            : SafePath(() => OS.GetSystemDir(OS.SystemDir.Documents));

        DocumentsResolution resolution = DocumentsPathPolicy.Resolve(overridePath, userData, platformPath, Directory.Exists);
        foreach (string rejection in resolution.Rejected)
        {
            GD.PushWarning($"[shell] documents candidate rejected: {rejection}");
        }

        _documents = resolution.Path;
        GD.Print($"[shell] documents={_documents} source={DocumentsPathPolicy.Token(resolution.Source)}");
        return _documents;
    }

    /// <summary>Where the imported game must sit: <c>&lt;Documents&gt;/Games/arterial</c>.</summary>
    public static string ImportPath() => GameLibraryFlow.ImportPath(DocumentsDirectory());

    /// <summary>The <c>&lt;Documents&gt;/Games</c> root the player copies packages into (folder names inside are free).</summary>
    public static string GamesRoot() => GameLibrary.GamesRoot(DocumentsDirectory());

    /// <summary>
    /// Where the preview page reads scripts from: the first usable game found by the library scan, whatever its folder is
    /// called; the Games root when nothing is installed yet (so the page still explains where to look).
    /// </summary>
    public static string GameDataRoot() =>
        GameLibraryFlow.Scan(DocumentsDirectory())
            .Entries
            .FirstOrDefault(entry => entry.Ok)?.Directory
        ?? GamesRoot();

    /// <summary>The value of a <c>--flag=value</c> argument, or null.</summary>
    private static string? FlagValue(string flag)
    {
        try
        {
            foreach (string argument in OS.GetCmdlineUserArgs())
            {
                if (argument.StartsWith(flag, StringComparison.Ordinal))
                {
                    string value = argument[flag.Length..];
                    return string.IsNullOrWhiteSpace(value) ? null : value;
                }
            }
        }
        catch (Exception)
        {
            // A command line that cannot be read means no override.
        }

        return null;
    }

    /// <summary>Reads one platform path, turning a platform failure into null (the next candidate answers).</summary>
    private static string? SafePath(Func<string> read)
    {
        try
        {
            string value = read();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
