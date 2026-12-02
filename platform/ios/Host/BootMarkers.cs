#if OME_IOS_PLATFORM
using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// The two markers that make "the process is alive but the engine entry never ran" visible.
/// </summary>
/// <remarks>
/// <para>
/// On iOS the engine entry is not ours: Godot's .NET module opens the AOT image and calls
/// <c>godotsharp_game_main_init</c>, which runs before any Godot scene — and therefore before <c>Main._Ready</c>, where the
/// platform layer starts. If that entry throws, neither the UI nor the platform log exists yet, and the report would say
/// only "the app closed". A module initializer in this assembly runs at image initialisation, i.e. inside that entry, so
/// it can leave a byte on disk before anything else: <c>stage=engine-entry-enter</c>. The platform layer then writes
/// <c>stage=main-ready</c> once <c>IosHost.Start()</c> runs.
/// </para>
/// <para>
/// <b>Reading them.</b> The last <c>stage=</c> line in <c>boot.log</c> is the answer:
/// <c>main-ready</c> = the entry ran to the point where our code exists;
/// <c>engine-entry-enter</c> alone = the entry began and never reached <c>Main</c> (a crash or an exception inside it).
/// The same session id appears on both lines and on the app log's <c>main=entered</c> line.
/// </para>
/// <para>
/// Writing is best effort: a marker that cannot be written must never break startup.
/// </para>
/// </remarks>
internal static class BootMarkers
{
    /// <summary>The engine entry has begun executing this image (written from the module initializer).</summary>
    internal const string EntryEntered = EngineBootMarks.EntryEntered;

    /// <summary>The app reached its own <c>Main</c>, so the entry completed and the platform layer exists.</summary>
    internal const string MainReady = EngineBootMarks.MainReady;

    /// <summary>Where the markers go: the diagnostics folder's parent, before the platform layer knows its layout.</summary>
    internal static string BootLogPath
    {
        get
        {
            string home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } fromShell
                ? fromShell
                : AppContext.BaseDirectory;
            return Path.Combine(home, "Documents", "OpenMaidLogs", "boot.log");
        }
    }

    /// <summary>
    /// Runs when this image is initialised — inside the engine entry Godot called. Not called by hand.
    /// </summary>
    // CA2255 warns that module initializers are for application code: this IS the application's own image (the game
    // assembly), and running at image initialisation is precisely the point — it is the only moment inside the engine
    // entry Godot called.
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void OnEngineEntry() => Append(EntryEntered);
#pragma warning restore CA2255

    /// <summary>Writes the marker that says the entry completed and the app's own code is running.</summary>
    internal static void OnMainReady() => Append(MainReady);

    /// <summary>Appends one marker line; same shape as the app log so one reader can parse both.</summary>
    /// <param name="stage">One of the two stage constants.</param>
    internal static void Append(string stage)
    {
        try
        {
            string path = BootLogPath;
            string? directory = Path.GetDirectoryName(path);
            if (directory is not null) Directory.CreateDirectory(directory);
            string line = $"{DateTimeOffset.UtcNow:yyyy-MM-dd'T'HH:mm:ss.fff'Z'} [INFO] "
                          + EngineBootMarks.Marker(stage, EngineLaunchSession.Id) + Environment.NewLine;
            File.AppendAllText(path, line);
        }
        catch (Exception)
        {
            // A marker that cannot be written is not worth failing a launch for.
        }
    }
}
#endif
