using System.Globalization;
using System.Text;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// <c>crash.txt</c>: the one record a process leaves when it dies of an exception.
/// </summary>
/// <remarks>
/// <para>
/// It installs the handlers .NET can still call before it aborts and writes the record synchronously (file flushed to
/// the device), because nothing after an unhandled exception is guaranteed to run. The first record wins: a cascade of
/// exceptions would otherwise bury the cause.
/// </para>
/// <para>
/// <b>What iOS will not give us</b>, and the report has to say so plainly rather than leave a user waiting for a file
/// that cannot exist:
/// </para>
/// <list type="bullet">
/// <item>A <b>SIGKILL</b> — the system killing the app for memory (jetsam), the watchdog, a user's force-quit, or a
/// reboot — runs no handler at all; there is no <c>crash.txt</c>, only the absence of the app.</item>
/// <item>A <b>native crash</b> (a fault inside Godot or FFmpeg) is not an exception. Catching it needs a native
/// signal handler we do not install, because doing so on iOS from managed code is unreliable and a handler that
/// itself crashes makes the report useless. The system's own crash log holds it (Settings → Privacy → Analytics).</item>
/// <item>A process killed while suspended runs nothing: the last log line is the evidence, which is why the log is
/// flushed on suspension.</item>
/// </list>
/// </remarks>
public sealed class CrashRecorder : IDisposable
{
    /// <summary>The file the contract names.</summary>
    public const string FileName = "crash.txt";

    private readonly object _gate = new();
    private readonly BuildStamp _stamp;
    private readonly Func<SceneSnapshot?> _lastScene;
    private readonly Action<LogLevel, string>? _log;
    private int _recorded;
    private bool _installed;

    /// <param name="directory">The <c>Diagnostics</c> folder.</param>
    /// <param name="stamp">What build this is, so the record is self-describing.</param>
    /// <param name="lastScene">The most recent scene, recorded with the crash.</param>
    /// <param name="log">Also told about the crash, when the process survives long enough to log it.</param>
    public CrashRecorder(string directory, BuildStamp stamp, Func<SceneSnapshot?> lastScene,
                         Action<LogLevel, string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(stamp);
        ArgumentNullException.ThrowIfNull(lastScene);
        Directory = SandboxPathPolicy.Normalize(directory);
        FilePath = Path.Combine(Directory, FileName);
        _stamp = stamp;
        _lastScene = lastScene;
        _log = log;
    }

    /// <summary>The <c>Diagnostics</c> folder.</summary>
    public string Directory { get; }

    /// <summary>The file written on a crash.</summary>
    public string FilePath { get; }

    /// <summary>Whether a record was written by this process.</summary>
    public bool HasRecorded => _recorded != 0;

    /// <summary>Starts watching for unhandled exceptions and unobserved task faults.</summary>
    public void Install()
    {
        if (_installed) return;
        _installed = true;
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception error)
                Record("unhandled-exception", error);
            else
                RecordText("unhandled-exception", eventArgs.ExceptionObject?.ToString() ?? "unknown");
        };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            Record("unobserved-task-exception", eventArgs.Exception);
            eventArgs.SetObserved();
        };
    }

    /// <summary>Records an exception; false when this process already wrote its one record, or the write failed.</summary>
    public bool Record(string kind, Exception error, string? context = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        return RecordText(kind, error.ToString(), context);
    }

    /// <summary>
    /// Records something that is not a managed exception — an assertion the game raised, or a fault the host noticed.
    /// </summary>
    public bool RecordText(string kind, string detail, string? context = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(detail);
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _recorded, 1) != 0) return false;
            var text = new StringBuilder();
            text.Append(DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
                .Append(" crash kind=").Append(kind).Append('\n');
            text.Append(_stamp.BuildLine).Append('\n');
            text.Append(_stamp.DataLine).Append('\n');
            if (context is { Length: > 0 }) text.Append("context=").Append(context).Append('\n');
            if (_lastScene() is { } scene) text.Append("last-scene=").Append(scene.ToLine(DateTimeOffset.UtcNow)).Append('\n');
            // Exceptions this recorder cannot see on iOS, stated where the reader will look for the missing record.
            text.Append("note=v1 captures managed exceptions and assertions only; SIGKILL (jetsam, watchdog, "
                        + "force-quit) and native faults run no managed handler and leave no record here\n");
            text.Append("detail:\n").Append(detail).Append('\n');
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                // Synchronous and flushed to the device: the process may not get another instruction.
                using var stream = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.Read);
                byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
                _log?.Invoke(LogLevel.Error, $"crash recorded: {kind} -> {FilePath}");
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke(LogLevel.Error, $"the crash record could not be written: {error.Message}");
                return false;
            }
        }
    }

    /// <summary>Stops watching. The handlers are harmless after disposal; the record flag stays as it was.</summary>
    public void Dispose()
    {
        _installed = false;
    }
}
