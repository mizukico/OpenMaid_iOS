namespace Ome.Platform.Ios;

/// <summary>How much a log line matters; the levels the engine's own messages already use.</summary>
public enum LogLevel
{
    /// <summary>Ordinary progress.</summary>
    Info,

    /// <summary>Something was not as expected but the app carries on.</summary>
    Warning,

    /// <summary>An operation failed.</summary>
    Error,
}

/// <summary>
/// The app's log file, in the sandbox's <see cref="SandboxFolder.Logs"/> folder, for a support report that survives the
/// app being killed.
/// </summary>
/// <remarks>
/// <para>
/// An iOS app's console output goes nowhere a user can reach, so a device run keeps its own record on disk. The file is
/// size-capped and rotated to one older file, so a long session cannot fill the container; every line is written under
/// a lock and flushed, so nothing is lost when iOS suspends or kills the process.
/// </para>
/// <para>
/// The log never holds a game's bytes, only names and counts, and no CI job ever reads it: the corpus and save data
/// stay out of the repository and out of workflow logs.
/// </para>
/// </remarks>
public sealed class PlatformLog
{
    private readonly object _gate = new();
    private readonly Action<LogLevel, string>? _mirror;
    private readonly long _maxBytes;
    private StreamWriter? _writer;

    /// <param name="directory">Where the log lives; created when missing.</param>
    /// <param name="fileName">The file's name, kept stable so a support instruction can name it.</param>
    /// <param name="maxBytes">The size at which the file rotates to <c>&lt;name&gt;.1</c>.</param>
    /// <param name="mirror">Also receives each line: the Godot host passes its own print, so a development run shows
    /// both.</param>
    public PlatformLog(string directory, string fileName = "ome-ios.log", long maxBytes = 4L * 1024 * 1024,
                       Action<LogLevel, string>? mirror = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1024);
        LogDirectory = SandboxPathPolicy.Normalize(directory);
        FilePath = Path.Combine(LogDirectory, SandboxPathPolicy.RequireSegment(fileName, nameof(fileName)));
        _maxBytes = maxBytes;
        _mirror = mirror;
    }

    /// <summary>The folder the log is written to.</summary>
    public string LogDirectory { get; }

    /// <summary>The log file.</summary>
    public string FilePath { get; }

    /// <summary>Writes one line: timestamp, level, channel and text.</summary>
    public void Write(LogLevel level, string channel, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(message);
        // "[LEVEL] [channel] message": the channel in brackets so a reader (the audit's launch-log checker, our own
        // tools/ios/check-engine-launch-log.py) can split it from the message without guessing at a colon.
        string line = $"{DateTimeOffset.UtcNow:yyyy-MM-dd'T'HH:mm:ss.fff'Z'} [{level.ToString().ToUpperInvariant()}] "
                      + $"[{channel}] {message}";
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded();
                _writer ??= new StreamWriter(
                    new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), leaveOpen: false)
                { AutoFlush = true };
                _writer.WriteLine(line);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A log that cannot be written must not fail the operation it was describing.
            }
        }
        _mirror?.Invoke(level, line);
    }

    /// <summary>Writes an ordinary progress line.</summary>
    public void Info(string channel, string message) => Write(LogLevel.Info, channel, message);

    /// <summary>Writes a line about something unexpected that did not stop the app.</summary>
    public void Warning(string channel, string message) => Write(LogLevel.Warning, channel, message);

    /// <summary>Writes a line about a failed operation.</summary>
    public void Error(string channel, string message) => Write(LogLevel.Error, channel, message);

    /// <summary>Flushes and closes the file; the next write opens it again. Called before the app suspends.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void RotateIfNeeded()
    {
        var file = new FileInfo(FilePath);
        if (!file.Exists || file.Length < _maxBytes) return;
        _writer?.Dispose();
        _writer = null;
        string older = FilePath + ".1";
        // One generation only: the older record is replaced, so the folder holds at most twice the cap.
        File.Move(FilePath, older, overwrite: true);
    }
}
