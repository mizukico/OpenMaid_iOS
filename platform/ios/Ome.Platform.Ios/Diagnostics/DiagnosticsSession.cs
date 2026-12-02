namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// The diagnostics package as one object: where it lives, what it records, what it exports.
/// </summary>
/// <remarks>
/// <para>
/// This is the runtime half of `内部文档 DIAGNOSTICS-SCHEMA.md（本仓库不含文档）` v1. It owns the folder, the build stamp, the scene
/// journal, the log, the crash record, frame validation and the zip. It never draws: a frame appears because the
/// frontend wrote its files and told this object, which then writes the manifest and checks that the frame is whole.
/// </para>
/// <para>
/// The folder is under the app's <b>Documents</b>, not the app-private Application Support the rest of the port uses,
/// on purpose: it is the one place the Files app can show, and in a LiveContainer build the in-app export button may
/// not exist at all. The user must be able to drag the folder out without our UI cooperating.
/// </para>
/// <para>
/// Everything is best-effort: a diagnostics failure must never take the game down with it, so every disk operation is
/// guarded and a failure is reported to the log rather than thrown — except where a caller passed impossible values,
/// which is a programming error and throws.
/// </para>
/// </remarks>
public sealed class DiagnosticsSession : IDisposable
{
    /// <summary>The package folder the contract names.</summary>
    public const string FolderName = "Diagnostics";

    /// <summary>The export folder, beside the package so the Files app shows both.</summary>
    public const string ExportsFolderName = "exports";

    /// <summary>The stamp file the contract names.</summary>
    public const string BuildFileName = "build.txt";

    private readonly object _gate = new();
    private readonly bool _enabled;
    private CaptureRequest? _pending;
    private int _nextSeq = 1;
    private int _sceneChanges;
    private bool _disposed;

    private DiagnosticsSession(IosSandboxLayout layout, DiagnosticsOptions options, BuildStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Layout = layout;
        Options = options.Validate();
        Stamp = stamp;
        _enabled = options.Enabled;

        string baseDirectory = Path.Combine(layout.DocumentsRoot, Options.DocumentsFolderName);
        Root = Path.Combine(baseDirectory, FolderName);
        ExportDirectory = Path.Combine(baseDirectory, ExportsFolderName);
        Scenes = new SceneJournal(Root, Options.SceneLines);
        Log = new DiagnosticsLog(Root, Options.MaxLogBytes, Options.LogGenerations);
        Crashes = new CrashRecorder(Root, stamp, () => Scenes.Current,
                                    (level, message) => Log.Write(level, "crash", message));
    }

    /// <summary>The sandbox the app writes to.</summary>
    public IosSandboxLayout Layout { get; }

    /// <summary>The limits in force.</summary>
    public DiagnosticsOptions Options { get; }

    /// <summary>Whether the package is produced at all.</summary>
    public bool Enabled => _enabled;

    /// <summary><c>&lt;Documents&gt;/&lt;folder&gt;/Diagnostics</c>.</summary>
    public string Root { get; }

    /// <summary><c>&lt;Documents&gt;/&lt;folder&gt;/exports</c>: where zips are written.</summary>
    public string ExportDirectory { get; }

    /// <summary>The build identity, with the data version once a game is attached.</summary>
    public BuildStamp Stamp { get; private set; }

    /// <summary><c>scene.txt</c>.</summary>
    public SceneJournal Scenes { get; }

    /// <summary><c>log-NNNN.txt</c>.</summary>
    public DiagnosticsLog Log { get; }

    /// <summary><c>crash.txt</c>.</summary>
    public CrashRecorder Crashes { get; }

    /// <summary>The package over an existing sandbox.</summary>
    public static DiagnosticsSession Create(IosSandboxLayout layout, DiagnosticsOptions? options = null,
                                            BuildStamp? stamp = null)
        => new(layout, options ?? new DiagnosticsOptions(), stamp ?? BuildStamp.FromBuild());

    /// <summary>
    /// Creates the folders, writes <c>build.txt</c>, installs the crash handlers and continues frame numbering from
    /// what is already on disk (so a restarted app appends instead of overwriting).
    /// </summary>
    public void Start()
    {
        if (!_enabled) return;
        try
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(ExportDirectory);
            WriteBuildFile();
            Crashes.Install();
            lock (_gate) _nextSeq = (FrameIndex.Scan(Root).LastOrDefault()?.Seq ?? 0) + 1;
            Log.Write(LogLevel.Info, "diag",
                      $"diagnostics started: root={Root} exports={ExportDirectory} stamp={Stamp.StampValue} "
                      + $"next_frame={_nextSeq}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.WriteException(LogLevel.Error, "diag", error, "the diagnostics package could not be created");
        }
    }

    /// <summary>Attaches the imported game's identity, which becomes <c>build.txt</c>'s second line.</summary>
    /// <param name="dataVersion">e.g. <c>SYS4438/v2.00/APPEND01-03</c>.</param>
    public void AttachGame(string dataVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataVersion);
        Stamp = Stamp with { DataVersion = dataVersion };
        if (!_enabled) return;
        WriteBuildFile();
        Log.Write(LogLevel.Info, "diag", $"data attached: {dataVersion}");
    }

    /// <summary>
    /// Records a scene transition: appends <c>scene.txt</c>, logs it, and asks for a frame when the sampler's turn
    /// comes. The script name must be the loaded one — the engine's own <c>Script.Name</c>.
    /// </summary>
    public string RecordScene(SceneSnapshot scene, DateTimeOffset? atUtc = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        scene.Validate();
        if (!_enabled) return "";
        string line = Scenes.Record(scene, atUtc);
        Log.Write(LogLevel.Info, "scene", line);
        int every = Options.SceneSamplesEvery;
        if (every <= 0) return line;
        int count;
        lock (_gate) count = ++_sceneChanges;
        if (count % every == 0) RequestCapture(CaptureTrigger.SceneChange, $"scene {scene.Id} (every {every})");
        return line;
    }

    /// <summary>Asks for a frame the frontend should capture at its next frame boundary.</summary>
    public void RequestCapture(CaptureTrigger trigger, string? reason = null)
    {
        if (!_enabled) return;
        lock (_gate)
        {
            // One pending capture at a time; the more informative reason wins, so an assertion is not replaced by a
            // sampler tick that arrives a moment later.
            if (_pending is null || Priority(trigger) > Priority(_pending.Trigger))
                _pending = new CaptureRequest(0, trigger, reason);
        }
    }

    /// <summary>
    /// Takes the pending capture, if any: allocates the frame number and creates <c>frames/NNNN/</c>. The frontend
    /// then writes the images, the trace and the manifest into that folder and calls <see cref="EndFrame"/>.
    /// </summary>
    public bool TryTakeCaptureRequest(out CaptureRequest request)
    {
        request = null!;
        if (!_enabled) return false;
        lock (_gate)
        {
            if (_pending is not { } pending) return false;
            return TakeLocked(pending, out request);
        }
    }

    /// <summary>
    /// Allocates the next frame for a caller that decides on its own to capture — the frontend's <c>IDiagnosticsHost</c>
    /// does, through <c>NextFrameDirectory</c>. A request the runtime queued is honoured first, so both paths share one
    /// numbering; otherwise <paramref name="trigger"/> names why this frame exists.
    /// </summary>
    public bool BeginFrame(out CaptureRequest request, CaptureTrigger trigger = CaptureTrigger.Manual,
                           string? reason = null)
    {
        request = null!;
        if (!_enabled) return false;
        lock (_gate)
        {
            CaptureRequest source = _pending ?? new CaptureRequest(0, trigger, reason);
            return TakeLocked(source, out request);
        }
    }

    private bool TakeLocked(CaptureRequest source, out CaptureRequest request)
    {
        request = null!;
        var taken = new CaptureRequest(_nextSeq++, source.Trigger, source.Reason);
        _pending = null;
        try
        {
            Directory.CreateDirectory(Path.Combine(Root, taken.RelativeDirectory));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.WriteException(LogLevel.Error, "diag", error, "a frame folder could not be created");
            return false;
        }
        Log.Write(LogLevel.Info, "frame",
                  $"capture {taken.FolderName} trigger={FrameIndex.TriggerName(taken.Trigger)}"
                  + (taken.Reason is { Length: > 0 } why ? $" reason={why}" : ""));
        request = taken;
        return true;
    }

    /// <summary>
    /// Closes a frame the frontend has finished writing: <b>validates its manifest</b> (the frontend writes it, the
    /// runtime only checks it), keeps the newest frame count, and rewrites <c>index.json</c>. A frame whose manifest is
    /// missing a contract field, contradicts itself, or names a file that is not there stays in the package but is
    /// recorded as incomplete with the reason, which is what a support report has to show.
    /// </summary>
    /// <param name="capture">What the frontend reports it wrote; the manifest is the authority for the files.</param>
    public void EndFrame(FrameCaptureInfo capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        if (!_enabled) return;
        try
        {
            IReadOnlyList<int> pruned = FrameIndex.Prune(Root, Options.MaxFrames);
            if (pruned.Count > 0)
                Log.Write(LogLevel.Info, "frame", $"pruned {pruned.Count} old frame(s): {string.Join(",", pruned)}");
            FrameValidation validation = FrameIndex.ValidateFrame(Root, capture.Seq);
            if (!validation.Complete)
                Log.Write(LogLevel.Warning, "frame",
                          $"frame {capture.Seq} is incomplete: missing [{string.Join(", ", validation.Missing)}] "
                          + $"errors [{string.Join("; ", validation.Errors)}]");
            FrameIndex.WriteIndex(Root, Stamp);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.WriteException(LogLevel.Error, "frame", error, $"frame {capture.Seq} could not be closed");
        }
    }

    /// <summary>Records an assertion: logged, and a frame is requested so the scene is captured with it.</summary>
    public void RecordAssertion(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_enabled) return;
        Log.Write(LogLevel.Error, "assert", message);
        RequestCapture(CaptureTrigger.Assert, message);
    }

    /// <summary>Records a caught exception: the log always, the crash file once, and a frame is requested.</summary>
    public void RecordException(string channel, Exception error, string? context = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!_enabled) return;
        Log.WriteException(LogLevel.Error, channel, error, context);
        Crashes.Record(channel, error, context);
        RequestCapture(CaptureTrigger.Assert, error.GetType().Name + ": " + error.Message);
    }

    /// <summary>The saves under <paramref name="directories"/> as hashes only, for the index.</summary>
    public IReadOnlyList<SaveFingerprint> FingerprintSaves(IEnumerable<string> directories)
        => _enabled ? SaveFingerprint.Collect(directories) : [];

    /// <summary>
    /// Writes <c>index.json</c>, packs the package and returns the zip. Saves are fingerprinted (never copied) when
    /// <paramref name="saveDirectories"/> is given.
    /// </summary>
    public BundleResult Export(IEnumerable<string>? saveDirectories = null)
    {
        if (!_enabled)
            throw new InvalidOperationException("the diagnostics package is disabled for this build");
        IReadOnlyList<SaveFingerprint> saves = saveDirectories is null
            ? []
            : FingerprintSaves(saveDirectories);
        FrameIndex.WriteIndex(Root, Stamp, saves);
        BundleResult result = DiagnosticsBundle.Create(Root, ExportDirectory, Stamp, saves, Options.MaxBundleBytes);
        FrameIndex.WriteIndex(Root, Stamp, saves, result.Summary);
        Log.Write(LogLevel.Info, "diag",
                  $"exported {Path.GetFileName(result.Path)} ({new FileInfo(result.Path).Length} bytes, "
                  + $"payload {result.UncompressedBytes}, dropped frames [{string.Join(",", result.Summary.DroppedFrames)}], "
                  + $"dropped logs [{string.Join(",", result.Summary.DroppedLogs)}])");
        return result;
    }

    /// <summary>Rewrites <c>index.json</c> without exporting (the frontend's frame writes call this through
    /// <see cref="EndFrame"/>; this is for a host that adds save metadata on its own).</summary>
    public void WriteIndex(IReadOnlyList<SaveFingerprint>? saves = null)
    {
        if (!_enabled) return;
        FrameIndex.WriteIndex(Root, Stamp, saves);
    }

    /// <summary>Flushes the log; the host calls this when iOS suspends the app.</summary>
    public void Flush()
    {
        if (!_enabled) return;
        Log.Flush();
    }

    /// <summary>Closes the log and stops watching for crashes.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Log.Close();
        Crashes.Dispose();
    }

    private void WriteBuildFile()
        => AtomicFileWriter.WriteAllText(Path.Combine(Root, BuildFileName), Stamp.ToFileText());

    private static int Priority(CaptureTrigger trigger) => trigger switch
    {
        CaptureTrigger.Assert => 3,
        CaptureTrigger.Manual => 2,
        _ => 1,
    };
}
