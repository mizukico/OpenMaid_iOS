using System.Globalization;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// <c>log-NNNN.txt</c>: the structured log the contract asks for, rotated within a byte budget.
/// </summary>
/// <remarks>
/// <para>
/// The file names are the contract's (<c>log-0001.txt</c> …). One file grows to <c>MaxTotalBytes / LogGenerations</c>,
/// then the next number starts; when there are more generations than allowed, the oldest is deleted. The budget is
/// therefore a hard ceiling that does not depend on how long the session ran — a device that cannot empty its log
/// will still not fill the container.
/// </para>
/// <para>
/// Every line is timestamped and carries a level and a channel, so a report can be read without the code that wrote
/// it. An exception line includes its full <c>ToString</c>: the stack is the point.
/// </para>
/// </remarks>
public sealed class DiagnosticsLog
{
    /// <summary>The name the contract gives a generation.</summary>
    public const string FilePrefix = "log-";

    private readonly object _gate = new();
    private readonly int _perFileBytes;
    private StreamWriter? _writer;
    private int _generation;

    /// <param name="directory">The <c>Diagnostics</c> folder.</param>
    /// <param name="maxTotalBytes">All generations together, at most.</param>
    /// <param name="generations">How many files the log rotates through.</param>
    /// <param name="minimumLevel">Lines below this level are dropped before they reach the disk.</param>
    public DiagnosticsLog(string directory, long maxTotalBytes = 20L * 1024 * 1024, int generations = 8,
                          LogLevel minimumLevel = LogLevel.Info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(generations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTotalBytes, 64L * 1024);
        Directory = SandboxPathPolicy.Normalize(directory);
        Generations = generations;
        MaxTotalBytes = maxTotalBytes;
        MinimumLevel = minimumLevel;
        _perFileBytes = (int)Math.Max(64L * 1024, maxTotalBytes / generations);
        _generation = PickStartingGeneration();
    }

    /// <summary>The <c>Diagnostics</c> folder.</summary>
    public string Directory { get; }

    /// <summary>All generations together, at most.</summary>
    public long MaxTotalBytes { get; }

    /// <summary>How many files the log rotates through.</summary>
    public int Generations { get; }

    /// <summary>Lines below this level are dropped.</summary>
    LogLevel MinimumLevel { get; }

    /// <summary>The file being written now.</summary>
    public string CurrentPath => FilePath(_generation);

    /// <summary>The level and channel of a line, then its text.</summary>
    public void Write(LogLevel level, string channel, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(message);
        if (level < MinimumLevel) return;
        string line = $"{DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)} "
                      + $"{Level(level)} {channel}: {message}";
        Append(line);
    }

    /// <summary>A line from a host that already formatted it (the app log mirrors into this one).</summary>
    public void WriteRaw(LogLevel level, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (level < MinimumLevel) return;
        Append(text);
    }

    /// <summary>An ordinary progress line.</summary>
    public void Info(string channel, string message) => Write(LogLevel.Info, channel, message);

    /// <summary>A line about something unexpected that did not stop the app.</summary>
    public void Warning(string channel, string message) => Write(LogLevel.Warning, channel, message);

    /// <summary>A line about a failed operation.</summary>
    public void Error(string channel, string message) => Write(LogLevel.Error, channel, message);

    /// <summary>
    /// An exception with its stack: the message line first, then the exception's own <c>ToString</c> indented, so the
    /// frames read as belonging to it.
    /// </summary>
    public void WriteException(LogLevel level, string channel, Exception error, string? context = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (level < MinimumLevel) return;
        Write(level, channel, (context is { Length: > 0 } ? context + ": " : "") + error.GetType().FullName
                              + ": " + error.Message);
        foreach (string line in error.ToString().Split('\n'))
            Append("    " + line.TrimEnd('\r'));
    }

    /// <summary>Flushes the current file; the next write opens it again. Called before the app suspends.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            _writer?.Flush();
        }
    }

    /// <summary>Closes the current file and drops the writer.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    /// <summary>Every generation on disk, oldest first.</summary>
    public IReadOnlyList<string> Files()
    {
        var files = new List<string>();
        for (int generation = Math.Max(1, _generation - Generations + 1); generation <= _generation; generation++)
            if (File.Exists(FilePath(generation))) files.Add(FilePath(generation));
        return files;
    }

    private void Append(string line)
    {
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                RotateIfNeeded();
                _writer ??= new StreamWriter(
                    new FileStream(CurrentPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                    leaveOpen: false) { AutoFlush = true };
                _writer.WriteLine(line);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A log that cannot be written must not fail the game; the console redirect already covers the reason.
            }
        }
    }

    private void RotateIfNeeded()
    {
        var file = new FileInfo(CurrentPath);
        if (!file.Exists || file.Length < _perFileBytes) return;
        _writer?.Dispose();
        _writer = null;
        _generation++;
        TrimGenerations();
    }

    /// <summary>Deletes the oldest generations until the count and the byte budget both hold.</summary>
    private void TrimGenerations()
    {
        foreach (string path in System.IO.Directory.EnumerateFiles(Directory, FilePrefix + "*.txt")
                     .Order(StringComparer.Ordinal))
        {
            bool overCount = _generation - GenerationOf(path) >= Generations;
            if (overCount) TryDelete(path);
        }
        long total = System.IO.Directory.EnumerateFiles(Directory, FilePrefix + "*.txt")
            .Sum(path => new FileInfo(path).Length);
        foreach (string path in System.IO.Directory.EnumerateFiles(Directory, FilePrefix + "*.txt")
                     .Order(StringComparer.Ordinal))
        {
            if (total <= MaxTotalBytes) break;
            // The oldest goes first, and never the file being written: dropping the newest evidence is what the
            // contract forbids.
            if (string.Equals(path, CurrentPath, StringComparison.Ordinal)) continue;
            long length = new FileInfo(path).Length;
            if (TryDelete(path)) total -= length;
        }
    }

    private int PickStartingGeneration()
    {
        int highest = 0;
        try
        {
            if (System.IO.Directory.Exists(Directory))
                foreach (string path in System.IO.Directory.EnumerateFiles(Directory, FilePrefix + "*.txt"))
                    highest = Math.Max(highest, GenerationOf(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Neither an unreadable folder nor a bad name stops the log; it starts at 0001 and overwrites nothing.
        }
        return Math.Max(1, highest);
    }

    private static int GenerationOf(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        return int.TryParse(stem.AsSpan(FilePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture,
                            out int generation)
            ? generation
            : 0;
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string FilePath(int generation)
        => Path.Combine(Directory, FilePrefix + generation.ToString("0000", CultureInfo.InvariantCulture) + ".txt");

    private static string Level(LogLevel level) => level switch
    {
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        _ => "INFO",
    };
}
