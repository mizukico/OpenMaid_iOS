using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Ome.Platform.Ios;

/// <summary>
/// The shell's run log: one UTF-8 text file under <c>Documents/OpenMaidLogs/</c>, plus a small in-memory tail so the
/// status page can show the last lines even when the file cannot be read back.
/// </summary>
/// <remarks>
/// <para>
/// The player cannot read the device console, so the app writes its own log next to its Documents and shows the path on
/// the status page: one screenshot then carries the run's state. Writes are deliberately tiny (append one line, flush
/// implicitly) and are triggered by events only — startup, page changes, library scans, exceptions and a user tap — never
/// by a per-frame recorder.
/// </para>
/// <para>
/// A write that fails (a full disk, a sandbox that changed) must not take the app down: the line stays in the in-memory
/// tail and <see cref="SizeBytes"/> reports what actually reached the file.
/// </para>
/// </remarks>
public sealed class ShellLog
{
    /// <summary>The folder under Documents that holds the run logs.</summary>
    public const string FolderName = "OpenMaidLogs";

    /// <summary>The stamp format of a log file name: <c>shell-20261203-091500.log</c>.</summary>
    public const string FileNamePattern = "shell-<yyyyMMdd-HHmmss>.log";

    /// <summary>How many lines the in-memory tail keeps (the page shows the last 40).</summary>
    public const int RingLimit = 400;

    private readonly object _gate = new();
    private readonly List<string> _ring = new();
    private readonly string _path;

    private ShellLog(string path)
    {
        _path = path;
    }

    /// <summary>The log file's full path.</summary>
    public string Path => _path;

    /// <summary>The file name a log started at <paramref name="now"/> gets.</summary>
    /// <param name="now">The moment the app started.</param>
    /// <returns><c>shell-&lt;yyyyMMdd-HHmmss&gt;.log</c>.</returns>
    public static string FileName(DateTimeOffset now) =>
        "shell-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log";

    /// <summary>Creates the log folder and file for this run.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <param name="now">The moment the app started (the file name's stamp).</param>
    /// <returns>The log.</returns>
    public static ShellLog Create(string documentsDirectory, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentsDirectory);
        string folder = System.IO.Path.Combine(documentsDirectory, FolderName);
        Directory.CreateDirectory(folder);
        string path = System.IO.Path.Combine(folder, FileName(now));
        var log = new ShellLog(path);
        log.Append($"# openmaid shell log started {now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        return log;
    }

    /// <summary>Appends one line to the file and the tail; a failed write is swallowed (it is still in the tail).</summary>
    /// <param name="line">The line, without its newline.</param>
    public void Append(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        lock (_gate)
        {
            _ring.Add(line);
            if (_ring.Count > RingLimit)
            {
                _ring.RemoveRange(0, _ring.Count - RingLimit);
            }

            try
            {
                File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The in-memory tail keeps the line; the page still shows the path and whatever size reached the disk.
            }
        }
    }

    /// <summary>Appends several lines.</summary>
    /// <param name="lines">The lines.</param>
    public void AppendRange(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (string line in lines)
        {
            Append(line);
        }
    }

    /// <summary>The last <paramref name="count"/> lines written this run, oldest first.</summary>
    /// <param name="count">How many lines.</param>
    /// <returns>The lines.</returns>
    public IReadOnlyList<string> Tail(int count)
    {
        lock (_gate)
        {
            return _ring.TakeLast(Math.Max(0, count)).ToList();
        }
    }

    /// <summary>How many bytes the file holds right now (0 when it cannot be read).</summary>
    public long SizeBytes
    {
        get
        {
            try
            {
                return new FileInfo(_path).Length;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }
}
