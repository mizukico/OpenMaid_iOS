using System;
using System.IO;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>Where the shell's screens find the app's Documents directory (one place, one fallback).</summary>
internal static class ShellPaths
{
    /// <summary>The app's Documents directory; on iOS this is the sandboxed Documents folder.</summary>
    public static string DocumentsDirectory()
    {
        string documents = OS.GetSystemDir(OS.SystemDir.Documents);
        if (!string.IsNullOrEmpty(documents) && Directory.Exists(documents))
        {
            return documents;
        }
        return ProjectSettings.GlobalizePath("user://");
    }

    /// <summary>Where the imported game must sit: <c>&lt;Documents&gt;/Games/arterial</c>.</summary>
    public static string ImportPath() => GameLibraryFlow.ImportPath(DocumentsDirectory());
}
