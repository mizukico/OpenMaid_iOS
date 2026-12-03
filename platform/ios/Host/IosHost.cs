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

    /// <summary>The run's layout (system install, LiveContainer, simulator, unknown), detected once at startup.</summary>
    public static RuntimeLayout Layout { get; private set; } = null!;

    /// <summary>The suspension flush every state-writing step hangs off.</summary>
    public static SuspensionFlush? Flush { get; private set; }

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

        // Which layout this is, with the evidence that decided it: the bundle location and its writability differ
        // between a system install and LiveContainer, and a support report must show which one it was.
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(environment);
        (bool bundleWritable, string probeEvidence) = RuntimeLayoutDetector.ProbeBundleWritable(environment.BundleDirectory);
        Layout = layout;
        foreach (string line in layout.Describe()) platform.Log.Info("layout", line);
        platform.Log.Info("layout", $"bundle-probe={bundleWritable} ({probeEvidence})");

        // How the engine was loaded, as the first thing after the layout: a device report has to tell "the engine was
        // never loaded" (no [engine] line) from "it loaded and then failed" (lines, then a crash).
        EngineIntegration.LogStartup(platform.Log);

        // The game library asks this process whether it actually carries an engine (W101): registering here, after the
        // layout and the engine lines, means the answer is available as soon as a game can be picked.
        EngineLaunchHost.Register(platform.Log);

        // M3: the entry ran before this code existed (Godot calls it, then loads the scene), so the module initializer
        // left `stage=engine-entry-enter` in boot.log; writing `stage=main-ready` now is what tells "the entry completed"
        // apart from "the entry began and then died". The app log gets the same fact with the session id.
        BootMarkers.OnMainReady();
        platform.Log.Info("engine", $"session={EngineLaunchSession.Id}");
        platform.Log.Info("engine", EngineLaunchText.MainEntered(EngineLaunchSession.Id));

        // The baseline performance line (W113): peak memory so far, plus zeroed percentiles until frames arrive.
        PerformanceReporter.Log(platform.Log, force: true);

        // The prologue's two run-time-only facts (W116): armed by the shell just before the prologue starts, then written
        // once. Not a per-frame channel: the prologue is a boot problem and the log must stay readable.
        Prologue = new PrologueTrace((level, line) => platform.Log.Write(level, "prologue", line));
        PrologueTraceHost.Attach(Prologue);

        // One flush, several sources: Godot's paused notification, focus loss, the native bridge, and the host's quit.
        // The steps are idempotent; the flush guarantees the schedule.
        var flush = new SuspensionFlush((level, line) => platform.Log.Write(level, "flush", line));
        flush.Register("platform-log", platform.Log.Close, order: 900);
        Flush = flush;
        // Any suspending notification flushes too, so a source nobody thought of still saves.
        platform.Activation.Suspending += () => flush.Request("activation.suspending");

        // An app started from its icon has no console: the engine's Console writes would be lost, and they are the
        // closest thing it has to a crash report. They land in the sandbox log instead.
        _consoleRedirect = ConsoleLogRedirect.Install(platform.Log);
        Platform = platform;

        DiagnosticsSession diagnostics = DiagnosticsSession.Create(platform.Layout);
        Diagnostics = diagnostics;
        diagnostics.Start();
        flush.Register("diagnostics", diagnostics.Flush, order: 800);
        diagnostics.Log.Write(LogLevel.Info, "diag", $"trace sink ready: {diagnostics.Root}");
        // The frontend's diagnostics seam gets its host now (deferred registration: Main._Ready only wires triggers,
        // and a capture asks for the host when a trigger fires, so the two need no ordering).
        IosDiagnosticsHost.Register();

        // The native mount point: iOS's own application notifications drive the same state machine and flush. This
        // call also keeps the exported C symbol alive in the NativeAOT link.
        NativeLifecycleBridge.Install(platform.Activation, flush, (level, line) => platform.Log.Write(level, "native", line));
        return platform;
    }

    /// <summary>
    /// Registers a step that runs when the app may be suspended — the host's save writing hangs here. It must be
    /// idempotent (call it twice in a second and nothing breaks) and write atomically; <paramref name="order"/> runs
    /// lower first, so caches are dropped after saves.
    /// </summary>
    public static void OnSuspension(string name, Action flush, int order = 100)
        => Flush?.Register(name, flush, order);

    /// <summary>Asks for a flush now (the host's quit path, or a manual "save" the user triggered).</summary>
    public static void FlushNow(string reason) => Flush?.Request(reason);

    /// <summary>The build stamp and data version a report quotes.</summary>
    public static BuildStamp? Stamp => Diagnostics?.Stamp;

    /// <summary>The prologue trace (W116); null until the platform layer starts.</summary>
    public static PrologueTrace? Prologue { get; private set; }

    /// <summary>
    /// The VM sink composed with the prologue trace: pass it where the VM's <c>ITraceSink</c> already goes.
    /// </summary>
    /// <param name="inner">The sink the shell already uses, or null.</param>
    public static Ome.Engine.Diagnostics.ITraceSink? PrologueSink(Ome.Engine.Diagnostics.ITraceSink? inner = null)
        => PrologueTraceHost.ComposeSink(Prologue, inner);

    /// <summary>
    /// The graphics <c>OpTrace</c> composed with the prologue trace: it records the picture behind global 12613 and checks
    /// that <c>set-texture</c> id 43 resolves to SO020A.AGF.
    /// </summary>
    /// <param name="inner">The op trace the shell already assigns, or null.</param>
    public static Action<string>? PrologueOps(Action<string>? inner = null)
        => PrologueTraceHost.ComposeOps(Prologue, inner);

    /// <summary>Arms the jump line: the next call-script the VM dispatches is TITLE's way into the prologue.</summary>
    public static void BeginPrologue()
    {
        if (Prologue is { } trace)
        {
            trace.Checkpoint(PrologueCheckpoint.ScriptLoad, true, "prologue requested");
            PrologueTraceHost.Begin(trace);
        }
    }

    /// <summary>Reports one prologue beat (the shell calls this when its own step passes or fails).</summary>
    /// <param name="checkpoint">Which beat.</param>
    /// <param name="ok">Whether it passed.</param>
    /// <param name="detail">What was seen.</param>
    public static void ReportPrologueCheckpoint(PrologueCheckpoint checkpoint, bool ok, string? detail = null)
        => Prologue?.Checkpoint(checkpoint, ok, detail);

    /// <summary>
    /// Observes the prologue's <c>audio-start</c> beat and reports it: the movie sink's heard time or the mixer's master-bus
    /// peak must prove sound, otherwise the beat is reported as unproven rather than as a pass.
    /// </summary>
    /// <param name="movieSink">The movie sink in use, when the prologue's sound is a movie's.</param>
    /// <param name="busName">The mixer bus the game's sound goes through (default <c>Master</c>).</param>
    /// <returns>Whether sound was observed, and the evidence line.</returns>
    public static Ome.Platform.Ios.Diagnostics.AudioStartProbe.Evidence ProbeAudioStart(
        Ome.Platform.Ios.Media.IAudioSink? movieSink = null, string busName = "Master")
        => AudioStartProbeHost.Probe(movieSink, busName);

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
    {
        Diagnostics?.RequestCapture(trigger, reason);
        // A capture is the moment a report is made: the numbers go with it.
        if (Platform is not null) PerformanceReporter.Log(Platform.Log, force: true);
    }

    /// <summary>Records one rendered frame's total time, for the p95 the budget judges.</summary>
    /// <param name="milliseconds">Frame time in milliseconds.</param>
    public static void RecordFrameTime(double milliseconds) => PerformanceReporter.Counters.RecordFrame(milliseconds);

    /// <summary>Records the decode part of one movie frame (the contract's ≤8 ms budget).</summary>
    /// <param name="milliseconds">Decode time in milliseconds.</param>
    public static void RecordMovieDecodeTime(double milliseconds) =>
        PerformanceReporter.Counters.RecordMovieDecode(milliseconds);

    /// <summary>Records one picture's decode plus texture upload (the 1024×576 ≤40/≤60 ms target).</summary>
    /// <param name="milliseconds">Decode plus upload, in milliseconds.</param>
    public static void RecordTextureUploadTime(double milliseconds) =>
        PerformanceReporter.Counters.RecordTextureUpload(milliseconds);

    /// <summary>Takes a memory reading and prints the performance line when the interval allows.</summary>
    public static void SamplePerformance() => PerformanceReporter.Log(Platform!.Log);

    /// <summary>Records an assertion: logged, and a frame is requested so the scene is captured with it.</summary>
    public static void RecordAssertion(string message) => Diagnostics?.RecordAssertion(message);

    /// <summary>
    /// Resolves what startup should do: start the engine on the installed game, stay on a "no data" screen, or fail with a
    /// reason. It never throws for missing data — an exception here used to abort the process before any UI existed
    /// (audit #W152 H1).
    /// </summary>
    /// <param name="gameId">The game the caller wants, or null to use <c>--game</c> and then the only install.</param>
    /// <param name="commandLine">Godot's user arguments, read for <c>--game &lt;id&gt;</c>.</param>
    /// <returns>The decision, with its sentence and its log line; the log line is written before returning.</returns>
    public static StartupDecision ResolveStartup(string? gameId, IReadOnlyList<string> commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        IosPlatform platform = Platform ?? Start();

        string gamesFolder = platform.Layout.Folder(SandboxFolder.Games);
        string? failure = null;
        string? failureType = null;
        GameScanResult scan;
        try
        {
            // The install is identified by its SYSTEM4.BIN magic, not by the folder's name: a user may call it anything, and
            // may drop the whole folder one level deeper (W219).
            scan = GameInstallScanner.Scan(gamesFolder, platform.Names);
        }
        catch (Exception error)
        {
            scan = new GameScanResult(gamesFolder, Directory.Exists(gamesFolder), [], []);
            failure = error.Message;
            failureType = error.GetType().Name;
        }

        string? requested = gameId is { Length: > 0 } named ? named : GameIdFrom(commandLine);
        GameInstall? chosen = requested is null
            ? (scan.Installs.Count == 1 ? scan.Installs[0] : null)
            : scan.Installs.FirstOrDefault(install =>
                string.Equals(install.GameId, requested, StringComparison.OrdinalIgnoreCase));

        string? resolvedId = chosen?.GameId ?? requested;
        string gameRoot = chosen?.Root ?? (resolvedId is null
            ? Path.Combine(gamesFolder, "arterial")
            : platform.Layout.GamePath(resolvedId));
        string dataRoot = resolvedId is null ? "" : platform.Layout.ProfilePath(resolvedId);
        if (chosen is not null) platform.Log.Info("startup", "install " + chosen.Describe());
        foreach (string problem in scan.Problems.Take(8))
            platform.Log.Warning("startup", "install-problem " + problem);

        var facts = new StartupFacts(gamesFolder, scan.FolderExists,
                                     scan.Installs.Select(install => install.GameId).ToArray(), requested,
                                     CatalogPresent: chosen is not null, resolvedId, gameRoot, dataRoot,
                                     Work: chosen?.Work.ToString().ToLowerInvariant(), failure, failureType);
        StartupDecision decision = StartupResolver.Decide(facts);
        platform.Log.Write(decision.CanStart ? LogLevel.Info : LogLevel.Warning, "startup", decision.LogLine);
        return decision;
    }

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
    /// <c>on_enter_background</c>, <c>on_focus_in</c>, <c>on_exit_background</c>). Measured on a device, this pair is
    /// <b>not</b> symmetric (two switches gave <c>paused=2 resumed=1</c>), so this is one of several sources for the
    /// same flush — the native bridge (<c>NativeLifecycleBridge</c>) reports iOS's own notifications as well, and the
    /// flush folds duplicates into one pass.
    /// </remarks>
    public static void HandleNotification(long what)
    {
        if (Platform is null) return;
        switch (what)
        {
            case (long)MainLoop.NotificationApplicationPaused:
                Platform.Activation.EnterBackground();
                Flush?.Request("godot.paused");
                break;
            case (long)MainLoop.NotificationApplicationResumed:
            case (long)MainLoop.NotificationApplicationFocusIn:
                Platform.Activation.Activate();
                break;
            case (long)MainLoop.NotificationApplicationFocusOut:
                Platform.Activation.Deactivate();
                // Focus loss alone can end in a kill (a call, the app switcher); writing here costs one pass.
                Flush?.Request("godot.focusOut");
                break;
        }
    }

    /// <summary>Puts the console back and closes both logs; the host calls this from <c>Main._ExitTree</c> or its quit path.</summary>
    public static void Stop()
    {
        // The library must not be left holding a launcher for a platform layer that has stopped.
        EngineLaunchHost.Unregister();
        Flush?.Request("host.stop");
        _consoleRedirect?.Dispose();
        _consoleRedirect = null;
        // Last numbers before the log closes (peak memory especially: it is a high-water mark).
        if (Platform is not null) PerformanceReporter.Log(Platform.Log, force: true);
        Diagnostics?.Dispose();
        Diagnostics = null;
        Platform?.Log.Close();
        // Clear the state so a later Start() really starts again: keeping Platform non-null made Start() return early,
        // and the launcher then stayed unregistered for the rest of the process (the library's yellow state for ever).
        Platform = null!;
        Layout = null!;
        Flush = null;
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
