using System.Globalization;
using System.Text;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>The components the engine log separates, so a report can be filtered by one tag.</summary>
public enum GameLogComponent
{
    /// <summary>Launch, entry and lifecycle points.</summary>
    Boot,

    /// <summary>The data-root resolution: which folder, how many installs, which one was chosen.</summary>
    Scan,

    /// <summary>The script VM: scripts loaded, instructions executed.</summary>
    Vm,

    /// <summary>Resource reads.</summary>
    Res,

    /// <summary>Text: the first sentence, decode failures.</summary>
    Text,

    /// <summary>Movies and sound.</summary>
    Media,

    /// <summary>State flushes on suspension.</summary>
    Flush,
}

/// <summary>
/// The engine's own running log — a human-readable narrative of what the game did, in one file per launch.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it exists.</b> The diagnostics package's <c>log-NNNN.txt</c> keeps what the platform layer observes (startup, flush,
/// diagnostics), which on a device came to eleven lines with no script or resource information: a problem report could not say
/// which script ran, which resource was read, or whether the first sentence reached the screen. This log is the missing half.
/// It is a different file family on purpose — <c>game-&lt;yyyyMMdd-HHmmss&gt;.log</c>, one per launch, appended (never truncated)
/// — while the diagnostics log stays the structured dump.
/// </para>
/// <para>
/// <b>Cost.</b> Default level is <see cref="GameLogLevel.Info"/>: milestones and failures only, with a hard ceiling of
/// <see cref="MaxLinesPerSecond"/> lines per second so a runaway loop cannot fill the container or cost frames. Resource opens
/// that succeed are <i>counted</i> rather than written (a scene opens hundreds); failures and the per-round summary are written.
/// <see cref="GameLogLevel.Debug"/> (the shell's <c>--log-level=debug</c> / <c>--trace-vm</c>) writes per-instruction and
/// per-resource lines for a reproduction.
/// </para>
/// <para>
/// <b>Never fatal.</b> A log that cannot be written falls back to <c>user://OpenMaidLogs</c> (the shell's own fallback) and says
/// so once; when that fails too the log goes quiet rather than taking the game down.
/// </para>
/// </remarks>
public sealed class GameLog : IDisposable
{
    /// <summary>The most lines the log writes in one second at <see cref="GameLogLevel.Info"/>; the rest are counted.</summary>
    public const int MaxLinesPerSecond = 50;

    private readonly object _gate = new();
    private readonly Action<LogLevel, string>? _mirror;
    private readonly Func<DateTimeOffset> _now;
    private readonly StringBuilder _line = new(160);
    private StreamWriter? _writer;
    private string? _directory;
    private DateTimeOffset _secondStart;
    private int _linesThisSecond;
    private bool _disposed;

    private GameLog(string directory, string path, GameLogLevel level, Action<LogLevel, string>? mirror,
                    Func<DateTimeOffset> now)
    {
        _directory = directory;
        FilePath = path;
        Level = level;
        _mirror = mirror;
        _now = now;
        _secondStart = now();
    }

    /// <summary>The file this log writes (the fallback's path after a fallback).</summary>
    public string FilePath { get; private set; }

    /// <summary>The level this log writes at.</summary>
    public GameLogLevel Level { get; }

    /// <summary>The folder the current file lives in.</summary>
    public string Folder => _directory ?? "";

    /// <summary>Successful resource opens counted since the last summary (they are not written line by line).</summary>
    public long ResourcesOpened { get; private set; }

    /// <summary>Failed resource opens, also written line by line.</summary>
    public long ResourcesFailed { get; private set; }

    /// <summary>Lines dropped by the per-second ceiling.</summary>
    public long Suppressed { get; private set; }

    /// <summary>Whether the log fell back to <c>user://OpenMaidLogs</c>.</summary>
    public bool FellBack { get; private set; }

    /// <summary>The launch file's name: <c>game-&lt;yyyyMMdd-HHmmss&gt;.log</c>.</summary>
    /// <param name="launchedAt">The launch time, local to the device.</param>
    public static string FileNameFor(DateTimeOffset launchedAt) =>
        "game-" + launchedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log";

    /// <summary>Parses the shell's level switch: <c>debug</c> enables per-instruction/per-resource lines, anything else is info.</summary>
    /// <param name="arguments">The user's command line.</param>
    public static GameLogLevel LevelFrom(IReadOnlyList<string>? arguments)
    {
        if (arguments is null) return GameLogLevel.Info;
        for (int index = 0; index < arguments.Count; index++)
        {
            string argument = arguments[index];
            if (argument is "--trace-vm") return GameLogLevel.Debug;
            string? value = argument.StartsWith("--log-level=", StringComparison.Ordinal)
                ? argument["--log-level=".Length..]
                : argument == "--log-level" && index + 1 < arguments.Count ? arguments[index + 1] : null;
            if (value is not null
                && (value.Equals("debug", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("trace", StringComparison.OrdinalIgnoreCase)))
                return GameLogLevel.Debug;
        }

        return GameLogLevel.Info;
    }

    /// <summary>Opens this launch's file; a same-second restart appends rather than truncating.</summary>
    /// <param name="directory">The log folder (the platform layer passes <c>&lt;Documents&gt;/OpenMaidLogs</c>).</param>
    /// <param name="level">The level to write at.</param>
    /// <param name="mirror">Also receives each line (the host mirrors to the console and the diagnostics log).</param>
    /// <param name="fallbackDirectory">Where to go when <paramref name="directory"/> cannot be written.</param>
    /// <param name="now">The clock; a test passes its own.</param>
    public static GameLog Create(string directory, GameLogLevel level = GameLogLevel.Info,
                                 Action<LogLevel, string>? mirror = null, string? fallbackDirectory = null,
                                 Func<DateTimeOffset>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Func<DateTimeOffset> clock = now ?? (() => DateTimeOffset.Now);
        string path = Path.Combine(directory, FileNameFor(clock()));
        var log = new GameLog(directory, path, level, mirror, clock);
        log.OpenOrFallback(fallbackDirectory);
        return log;
    }

    /// <summary>Writes a milestone at info level.</summary>
    /// <param name="component">The component tag.</param>
    /// <param name="text">The line's text.</param>
    public void Info(GameLogComponent component, string text) => Write(GameLogLevel.Info, component, text);

    /// <summary>Writes a per-instruction/per-resource line; only at <see cref="GameLogLevel.Debug"/>.</summary>
    /// <param name="component">The component tag.</param>
    /// <param name="text">The line's text.</param>
    public void Debug(GameLogComponent component, string text) => Write(GameLogLevel.Debug, component, text);

    /// <summary>Writes something unexpected that did not stop the game.</summary>
    /// <param name="component">The component tag.</param>
    /// <param name="text">The line's text.</param>
    public void Warning(GameLogComponent component, string text) => Write(GameLogLevel.Warning, component, text);

    /// <summary>Writes a failure.</summary>
    /// <param name="component">The component tag.</param>
    /// <param name="text">The line's text.</param>
    public void Error(GameLogComponent component, string text) => Write(GameLogLevel.Error, component, text);

    /// <summary>The data-root decision, as one line: folder, install count, chosen root, work and where it came from.</summary>
    /// <param name="root">The games folder that was scanned.</param>
    /// <param name="games">How many complete installs the scan found.</param>
    /// <param name="chosen">The chosen install's root, or null.</param>
    /// <param name="work">The work the magic named, or null.</param>
    /// <param name="source">Where the root came from: <c>shell-arg</c>, <c>scan</c> or <c>none</c>.</param>
    public void Scan(string root, int games, string? chosen, string? work, string source) =>
        Info(GameLogComponent.Scan, $"root={root} games={games} chosen={chosen ?? "<none>"} "
                                    + $"work={work ?? "unknown"} source={source}");

    /// <summary>No data was found: the reason, the folder that was searched and where the Documents root came from.</summary>
    /// <param name="reason">Why nothing was usable (<c>games-missing</c>, <c>game-incomplete</c>, …).</param>
    /// <param name="root">The games folder that was searched.</param>
    /// <param name="documentsSource">Where the Documents root came from: <c>user-data</c> or <c>HOME</c>.</param>
    public void NoGame(string reason, string root, string documentsSource) =>
        Info(GameLogComponent.Scan, $"no-game reason={reason} root={root} games=0 source=scan "
                                    + $"documents={documentsSource}");

    /// <summary>A script was loaded.</summary>
    /// <param name="script">The script's name (the resolved <c>$N$</c> name).</param>
    /// <param name="bytes">Its size.</param>
    public void ScriptLoaded(string script, int bytes) =>
        Info(GameLogComponent.Vm, $"script={script} loaded bytes={bytes}");

    /// <summary>The first instruction of interest: opcode and offset, for the "did the script run" question.</summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="offset">Its offset in the script.</param>
    public void Opcode(long opcode, long offset) =>
        Info(GameLogComponent.Vm, $"exec opcode=0x{opcode:x} at=0x{offset:x}");

    /// <summary>The first sentence reached the screen.</summary>
    /// <param name="chars">How many characters.</param>
    /// <param name="sentence">The sentence itself.</param>
    public void FirstText(int chars, string sentence) =>
        Info(GameLogComponent.Text, $"first-text chars={chars} sentence=\"{sentence}\"");

    /// <summary>One resource read that worked: counted, not written (a scene opens hundreds).</summary>
    /// <param name="name">The resource name.</param>
    /// <param name="kind">Its kind (<c>agf</c>/<c>alf</c>/<c>bin</c>).</param>
    public void ResourceOpened(string name, string kind)
    {
        lock (_gate) ResourcesOpened++;
        Debug(GameLogComponent.Res, $"open name={name} ok kind={kind}");
    }

    /// <summary>A resource read that failed: always written, with the reason.</summary>
    /// <param name="name">The resource name.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="reason">Why it failed.</param>
    public void ResourceFailed(string name, string kind, string reason)
    {
        lock (_gate) ResourcesFailed++;
        Write(GameLogLevel.Warning, GameLogComponent.Res, $"open name={name} fail kind={kind} reason={reason}");
    }

    /// <summary>The per-round resource summary, so the counts are in the log without a line per picture.</summary>
    public void ResourceSummary() =>
        Info(GameLogComponent.Res, $"opened={ResourcesOpened} failed={ResourcesFailed}");

    /// <summary>A movie that could not play (the FFmpeg fallback's own sentence).</summary>
    /// <param name="warning">The fallback's warning line.</param>
    public void MediaUnavailable(string warning) => Warning(GameLogComponent.Media, warning);

    /// <summary>One state flush: the sources folded into it and how many steps ran.</summary>
    /// <param name="sources">The sources, in arrival order.</param>
    /// <param name="steps">How many steps ran.</param>
    public void Flush(IEnumerable<string> sources, int steps) =>
        Info(GameLogComponent.Flush, $"sources={string.Join(",", sources)} steps={steps}");

    /// <summary>Closes the file.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void Write(GameLogLevel level, GameLogComponent component, string text)
    {
        if (level < Level) return;               // debug lines are dropped at the info threshold
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            if (_disposed) return;
            DateTimeOffset now = _now();
            if (now - _secondStart >= TimeSpan.FromSeconds(1))
            {
                _secondStart = now;
                _linesThisSecond = 0;
            }

            if (++_linesThisSecond > MaxLinesPerSecond)
            {
                Suppressed++;
                return;
            }

            _line.Clear();
            _line.Append(now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
                 .Append(" [").Append(LevelName(level)).Append("] [")
                 .Append(ComponentName(component)).Append("] ").Append(text);
            string line = _line.ToString();
            WriteLine(line);
            // Console and the diagnostics log get the same text; the mirror is best effort.
            try
            {
                _mirror?.Invoke(level == GameLogLevel.Debug ? LogLevel.Info
                                    : level == GameLogLevel.Warning ? LogLevel.Warning
                                    : level == GameLogLevel.Error ? LogLevel.Error
                                    : LogLevel.Info,
                                line);
            }
            catch (Exception)
            {
                // A mirror that throws must not stop the game's own log.
            }
        }
    }

    private void WriteLine(string line)
    {
        if (_writer is null) return;
        try
        {
            _writer.WriteLine(line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // Quietly: the game log is a diagnostic, never a requirement.
            TryFallbackAgain();
        }
    }

    private void OpenOrFallback(string? fallbackDirectory)
    {
        try
        {
            System.IO.Directory.CreateDirectory(_directory!);
            _writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                AutoFlush = true,
            };
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            FallBack(fallbackDirectory, error);
        }
    }

    private void TryFallbackAgain()
    {
        _writer?.Dispose();
        _writer = null;
        FallBack(fallbackDirectory: null, new IOException("the log file became unwritable"));
    }

    private void FallBack(string? fallbackDirectory, Exception error)
    {
        if (FellBack) return;                    // one fallback only: a second failure goes quiet
        FellBack = true;
        if (string.IsNullOrWhiteSpace(fallbackDirectory))
        {
            _mirror?.Invoke(LogLevel.Warning, $"[log] game log unavailable: {error.GetType().Name}: {error.Message}");
            return;
        }

        try
        {
            System.IO.Directory.CreateDirectory(fallbackDirectory!);
            string path = Path.Combine(fallbackDirectory!, FileNameFor(_now()));
            _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                AutoFlush = true,
            };
            _directory = fallbackDirectory;
            FilePath = path;
            _writer.WriteLine($"{_now():yyyy-MM-dd'T'HH:mm:ss.fff'Z'} [WARNING] [log] "
                              + $"fallback to user://OpenMaidLogs after {error.GetType().Name}: {error.Message}");
            _mirror?.Invoke(LogLevel.Warning,
                            $"[log] fallback to user://OpenMaidLogs after {error.GetType().Name}: {error.Message}");
        }
        catch (Exception again) when (again is IOException or UnauthorizedAccessException)
        {
            _mirror?.Invoke(LogLevel.Warning,
                            $"[log] game log unavailable (both folders): {again.GetType().Name}: {again.Message}");
        }
    }

    private static string LevelName(GameLogLevel level) => level switch
    {
        GameLogLevel.Debug => "DEBUG",
        GameLogLevel.Warning => "WARNING",
        GameLogLevel.Error => "ERROR",
        _ => "INFO",
    };

    private static string ComponentName(GameLogComponent component) => component switch
    {
        GameLogComponent.Boot => "boot",
        GameLogComponent.Scan => "scan",
        GameLogComponent.Vm => "vm",
        GameLogComponent.Res => "res",
        GameLogComponent.Text => "text",
        GameLogComponent.Media => "media",
        _ => "flush",
    };
}

/// <summary>
/// What the game log writes, ordered from most verbose to least: a line is written when its level is at or above the log's
/// threshold, so <see cref="Debug"/> (a reproduction run) keeps everything and <see cref="Info"/> (the default) keeps milestones,
/// warnings and errors.
/// </summary>
public enum GameLogLevel
{
    /// <summary>Everything, including per-instruction and per-resource lines.</summary>
    Debug = 0,

    /// <summary>Milestones and failures only; the default.</summary>
    Info = 1,

    /// <summary>Problems that did not stop the game.</summary>
    Warning = 2,

    /// <summary>Failures.</summary>
    Error = 3,
}
