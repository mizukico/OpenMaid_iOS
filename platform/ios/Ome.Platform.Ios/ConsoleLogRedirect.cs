using System.Text;

namespace Ome.Platform.Ios;

/// <summary>
/// Sends <see cref="Console"/>'s standard output and error to the app's log file, for the platforms that have no
/// console to read.
/// </summary>
/// <remarks>
/// <para>
/// The engine reports through <see cref="Console.Error"/> in the places where the native AGE would have written to a
/// terminal (a failed surface publication, a cursor it could not decode, a warning from a native). An iOS app started
/// from its icon has no console attached, so on the device those lines would simply be lost — which is exactly the
/// class of problem a support report needs. With the redirect installed they land in
/// <see cref="PlatformLog.FilePath"/> beside everything else, at warning level.
/// </para>
/// <para>
/// A line is written when it ends: the engine writes fragments, and a log file of half lines is worse than none. The
/// redirect is installed by <c>IosHost.Start</c> and removed when the app exits.
/// </para>
/// </remarks>
public sealed class ConsoleLogRedirect : IDisposable
{
    private readonly PlatformLog _log;
    private readonly TextWriter _originalOut;
    private readonly TextWriter _originalError;
    private readonly LineWriter _out;
    private readonly LineWriter _error;
    private bool _disposed;

    private ConsoleLogRedirect(PlatformLog log, LogLevel outLevel, LogLevel errorLevel, string channel)
    {
        _log = log;
        _originalOut = Console.Out;
        _originalError = Console.Error;
        _out = new LineWriter(log, outLevel, channel);
        _error = new LineWriter(log, errorLevel, channel);
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    /// <summary>
    /// Routes <see cref="Console.Out"/> at <see cref="LogLevel.Info"/> and <see cref="Console.Error"/> at
    /// <see cref="LogLevel.Warning"/> into <paramref name="log"/> until the result is disposed.
    /// </summary>
    public static ConsoleLogRedirect Install(PlatformLog log, string channel = "console")
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        return new ConsoleLogRedirect(log, LogLevel.Info, LogLevel.Warning, channel);
    }

    /// <summary>Puts the process's original writers back; the next line written to the console is not logged.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Console.SetOut(_originalOut);
        Console.SetError(_originalError);
        _out.Flush();
        _error.Flush();
        _out.Dispose();
        _error.Dispose();
    }

    /// <summary>A writer that collects characters until a line is complete, then records that line once.</summary>
    private sealed class LineWriter : TextWriter
    {
        private readonly PlatformLog _log;
        private readonly LogLevel _level;
        private readonly string _channel;
        private readonly StringBuilder _pending = new();
        private readonly object _gate = new();

        public LineWriter(PlatformLog log, LogLevel level, string channel)
        {
            _log = log;
            _level = level;
            _channel = channel;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_gate)
            {
                if (value == '\n')
                {
                    EmitLocked();
                    return;
                }
                if (value != '\r') _pending.Append(value);
                // A writer with no newline in sight still must not grow without bound.
                if (_pending.Length >= MaxLineLength) EmitLocked();
            }
        }

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            foreach (char character in value) Write(character);
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Write('\n');
        }

        public override void Flush()
        {
            lock (_gate)
            {
                if (_pending.Length > 0) EmitLocked();
            }
        }

        private const int MaxLineLength = 8 * 1024;

        private void EmitLocked()
        {
            if (_pending.Length == 0) return;
            _log.Write(_level, _channel, _pending.ToString());
            _pending.Clear();
        }
    }
}
