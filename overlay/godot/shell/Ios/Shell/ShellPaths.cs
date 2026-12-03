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

    /// <summary>
    /// The app's Documents directory; on iOS this is the sandboxed Documents folder. A headless run can point it at a
    /// throwaway directory (<see cref="DocumentsFlag"/>) so a smoke test never scans the real one — on a device that flag
    /// is simply absent and the platform answer is used.
    /// </summary>
    public static string DocumentsDirectory()
    {
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith(DocumentsFlag, StringComparison.Ordinal))
            {
                string override_ = argument[DocumentsFlag.Length..];
                if (!string.IsNullOrWhiteSpace(override_))
                {
                    return override_;
                }
            }
        }

        string documents = OS.GetSystemDir(OS.SystemDir.Documents);
        if (!string.IsNullOrEmpty(documents) && Directory.Exists(documents))
        {
            return documents;
        }
        return ProjectSettings.GlobalizePath("user://");
    }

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
}
