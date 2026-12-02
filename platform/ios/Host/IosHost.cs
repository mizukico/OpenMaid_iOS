#if OME_IOS_PLATFORM
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Ome.Engine.Diagnostics;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// The Godot host's only door into the platform layer: it creates it, hands it the lifecycle notifications, and asks it
/// for the arguments the engine starts with.
/// </summary>
/// <remarks>
/// <para>
/// This file is compiled into the Godot assembly (see <c>platform/ios/Ome.Platform.Ios.props</c>) because it uses Godot
/// types, and it is the one place in the port where Godot and iOS meet. The rules themselves live in the platform
/// layer, which holds no Godot type and is unit-tested on a development host.
/// </para>
/// <para>
/// The host calls <see cref="Start"/> in <c>Main._Ready</c> before reading any argument, forwards Godot's
/// notifications from an overridden <c>_Notification</c>, and builds its command line through
/// <see cref="StartupArguments"/> instead of a current-working-directory search.
/// </para>
/// </remarks>
public static class IosHost
{
    /// <summary>The platform layer for this process; null until <see cref="Start"/>, which the host calls once.</summary>
    public static IosPlatform Platform { get; private set; } = null!;

    /// <summary>The diagnostics package; null until <see cref="Start"/>, or when the build disables it.</summary>
    public static DiagnosticsSession? Diagnostics { get; private set; }

    private static ConsoleLogRedirect? _consoleRedirect;

    /// <summary>Whether the platform layer is up.</summary>
    public static bool IsRunning => Platform is not null;

    /// <summary>
    /// Creates the sandbox, starts logging and the diagnostics package, and arms the lifecycle. Called once, first
    /// thing in <c>Main._Ready</c>.
    /// </summary>
    public static IosPlatform Start()
    {
        if (Platform is not null) return Platform;
        PlatformEnvironment environment = PlatformEnvironment.FromCurrentProcess();
        // The app log mirrors into both places: Godot's console (a development run) and the diagnostics package under
        // Documents, which is the copy a user can drag out of the Files app.
        IosPlatform platform = IosPlatform.Create(environment, mirror: MirrorEverywhere);
        platform.Start();
        // An app started from its icon has no console: the engine's Console writes would be lost, and they are the
        // closest thing it has to a crash report. They land in the sandbox log instead.
        _consoleRedirect = ConsoleLogRedirect.Install(platform.Log);
        // iOS may kill the process after it suspends, so both logs are flushed on the way out: what a support report
        // needs is already on disk.
        platform.Activation.Suspending += () =>
        {
            Diagnostics?.Flush();
            platform.Log.Close();
        };
        Platform = platform;

        DiagnosticsSession diagnostics = DiagnosticsSession.Create(platform.Layout);
        Diagnostics = diagnostics;
        diagnostics.Start();
        diagnostics.Log.Write(LogLevel.Info, "diag", $"trace sink ready: {diagnostics.Root}");
        return platform;
    }

    /// <summary>The build stamp and data version a report quotes.</summary>
    public static BuildStamp? Stamp => Diagnostics?.Stamp;

    /// <summary>Attaches the imported game's identity to <c>build.txt</c> (e.g. <c>SYS4438/v2.00/APPEND01-03</c>).</summary>
    public static void AttachGame(string dataVersion) => Diagnostics?.AttachGame(dataVersion);

    /// <summary>
    /// The trace sink that fills <c>scene.txt</c>: pass it where the VM's <c>ITraceSink</c> goes, composed with any
    /// sink the host already uses. <paramref name="mode"/> and <paramref name="chapter"/> are the frontend's knowledge
    /// (<c>adv</c>/<c>battle</c>/the chapter); a null mode is recorded as <c>unknown</c> rather than guessed.
    /// </summary>
    public static ITraceSink? TraceSink(Func<string?>? mode = null, Func<string?>? chapter = null,
                                        ITraceSink? inner = null)
        => Diagnostics is null ? inner : DiagnosticsTraceSink.Compose(inner, new DiagnosticsTraceSink(Diagnostics, mode, chapter));

    /// <summary>Records a scene the engine did not see through the trace sink (a menu, for instance).</summary>
    public static void RecordScene(string script, string mode, string? chapter = null)
        => Diagnostics?.RecordScene(SceneSnapshot.FromScript(script, mode, chapter));

    /// <summary>Asks for a frame: the manual trigger, and the assertion path.</summary>
    public static void RequestCapture(CaptureTrigger trigger, string? reason = null)
        => Diagnostics?.RequestCapture(trigger, reason);

    /// <summary>Records an assertion: logged, and a frame is requested so the scene is captured with it.</summary>
    public static void RecordAssertion(string message) => Diagnostics?.RecordAssertion(message);

    /// <summary>
    /// The launch arguments for the single game this build plays: <c>--game-root</c> and <c>--data-root</c> from the
    /// sandbox, never a working-directory or executable-folder search.
    /// </summary>
    /// <param name="commandLine">Godot's user arguments (<c>OS.GetCmdlineUserArgs()</c>), read for a <c>--game &lt;id&gt;</c>
    /// when the host does not name one itself.</param>
    /// <param name="gameId">The game to start, when the host already knows it (a game library will); null asks the
    /// command line, and then the only installed game.</param>
    /// <exception cref="GameNotInstalledException">No install has the game's catalog, or the case was ambiguous.</exception>
    public static IReadOnlyList<string> StartupArguments(string? gameId, IReadOnlyList<string> commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        IosPlatform platform = Platform ?? Start();
        string resolved = gameId is { Length: > 0 } named
            ? named
            : GameIdFrom(commandLine) ?? SingleInstalledGame(platform);
        // The engine refuses a root without a catalog anyway; naming the folder here says what to import.
        IosLaunchPlan.RequireGameRoot(platform.Layout, resolved, platform.Names);
        platform.Log.Info("startup", $"game '{resolved}' from {platform.Layout.GamePath(resolved)}");
        return IosLaunchPlan.Arguments(platform.Layout, resolved);
    }

    /// <summary>
    /// Feeds Godot's lifecycle notifications to the platform layer. Called from the host's <c>_Notification</c>; a
    /// notification this layer does not act on is ignored.
    /// </summary>
    /// <remarks>
    /// On iOS Godot sends focus out and application paused on the way to the background, focus in and application
    /// resumed on the way back (Godot 4.7's <c>drivers/apple_embedded</c>: <c>on_focus_out</c>,
    /// <c>on_enter_background</c>, <c>on_focus_in</c>, <c>on_exit_background</c>). The paused/resumed pair is the one
    /// whose window is bounded, so it is what suspends the app; focus in/out only stops frames.
    /// </remarks>
    public static void HandleNotification(long what)
    {
        if (Platform is null) return;
        switch (what)
        {
            case (long)MainLoop.NotificationApplicationPaused:
                Platform.Activation.EnterBackground();
                break;
            case (long)MainLoop.NotificationApplicationResumed:
            case (long)MainLoop.NotificationApplicationFocusIn:
                Platform.Activation.Activate();
                break;
            case (long)MainLoop.NotificationApplicationFocusOut:
                Platform.Activation.Deactivate();
                break;
        }
    }

    /// <summary>Puts the console back and closes both logs; the host calls this from <c>Main._ExitTree</c> or its quit path.</summary>
    public static void Stop()
    {
        _consoleRedirect?.Dispose();
        _consoleRedirect = null;
        Diagnostics?.Dispose();
        Diagnostics = null;
        Platform?.Log.Close();
    }

    private static string? GameIdFrom(IReadOnlyList<string> commandLine)
    {
        for (int index = 0; index < commandLine.Count - 1; index++)
            if (commandLine[index] == "--game")
                return commandLine[index + 1];
        return null;
    }

    private static string SingleInstalledGame(IosPlatform platform)
    {
        string games = platform.Layout.Folder(SandboxFolder.Games);
        string[] installed = Directory.Exists(games)
            ? Directory.EnumerateDirectories(games).Select(Path.GetFileName).OfType<string>().ToArray()
            : [];
        return installed.Length switch
        {
            1 => installed[0],
            0 => throw new GameNotInstalledException("<none>", games, IosLaunchPlan.CatalogName),
            _ => throw new InvalidOperationException(
                $"'{games}' holds {installed.Length} games; name one with --game <id>: {string.Join(", ", installed)}"),
        };
    }

    /// <summary>Every log line goes to Godot's console and to the diagnostics log a user can hand over.</summary>
    private static void MirrorEverywhere(LogLevel level, string line)
    {
        Diagnostics?.Log.WriteRaw(level, line);
        switch (level)
        {
            case LogLevel.Error:
                GD.PushError(line);
                break;
            case LogLevel.Warning:
                GD.PushWarning(line);
                break;
            default:
                GD.Print(line);
                break;
        }
    }
}
#endif
