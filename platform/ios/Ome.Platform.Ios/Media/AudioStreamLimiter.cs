namespace Ome.Platform.Ios.Media;

/// <summary>
/// The cap on audio streams playing at once (8: four buses × two, per `PERF-BUDGET-2026-12-02.md` §4), with a visible
/// refusal instead of a silent drop.
/// </summary>
/// <remarks>
/// A stream that cannot start must say why and who is holding the slots: "the voice line did not play" with no reason is the
/// kind of bug that costs a round trip. The lease releases on dispose, so a stream that stops for any reason frees its slot.
/// </remarks>
public sealed class AudioStreamLimiter
{
    /// <summary>How many streams may play at once.</summary>
    public const int DefaultMaxConcurrent = 8;

    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private readonly Action<string>? _log;

    /// <summary>Creates a limiter; the port always uses <see cref="DefaultMaxConcurrent"/>.</summary>
    /// <param name="maxConcurrent">The cap (must be positive).</param>
    /// <param name="log">Receives one line when a stream is refused or a lease is released.</param>
    public AudioStreamLimiter(int maxConcurrent = DefaultMaxConcurrent, Action<string>? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrent);
        MaxConcurrent = maxConcurrent;
        _log = log;
    }

    /// <summary>The cap.</summary>
    public int MaxConcurrent { get; }

    /// <summary>Streams currently holding a slot.</summary>
    public int Active => _open.Count;

    /// <summary>Streams refused because the cap was full.</summary>
    public int Rejected { get; private set; }

    /// <summary>Leases handed out since the process started.</summary>
    public int Opened { get; private set; }

    /// <summary>
    /// Takes a slot for <paramref name="id"/>; when the cap is full the stream is refused with a reason naming the holders.
    /// </summary>
    /// <param name="id">The stream's identity (a BGM path, a voice id) for the log and the reason.</param>
    /// <param name="lease">The slot to dispose when the stream stops; null when refused.</param>
    /// <param name="reason">Why it was refused, or null on success.</param>
    /// <returns>Whether a slot was taken.</returns>
    public bool TryOpen(string id, out AudioStreamLease? lease, out string? reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_open.Count >= MaxConcurrent)
        {
            Rejected++;
            reason = $"audio streams at the cap {MaxConcurrent}; '{id}' refused (playing: {string.Join(", ", _open)})";
            lease = null;
            _log?.Invoke(reason);
            return false;
        }

        _open.Add(id);
        Opened++;
        lease = new AudioStreamLease(this, id);
        reason = null;
        return true;
    }

    /// <summary>Whether <paramref name="id"/> holds a slot.</summary>
    /// <param name="id">The stream's identity.</param>
    public bool IsOpen(string id) => _open.Contains(id);

    /// <summary>Releases a slot (idempotent; an unknown id changes nothing).</summary>
    /// <param name="id">The stream's identity.</param>
    internal void Release(string id)
    {
        if (!_open.Remove(id)) return;
        _log?.Invoke($"audio stream '{id}' released; {_open.Count}/{MaxConcurrent} in use");
    }

    /// <summary>The counters as one machine-readable line.</summary>
    public string Summary() =>
        $"audio_streams={Active}/{MaxConcurrent} opened={Opened} refused={Rejected}";
}

/// <summary>A slot handed out by <see cref="AudioStreamLimiter"/>; disposing releases it exactly once.</summary>
public sealed class AudioStreamLease : IDisposable
{
    private readonly AudioStreamLimiter _limiter;
    private bool _disposed;

    internal AudioStreamLease(AudioStreamLimiter limiter, string id)
    {
        _limiter = limiter;
        Id = id;
    }

    /// <summary>The stream's identity.</summary>
    public string Id { get; }

    /// <summary>Releases the slot; calling it twice does nothing.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _limiter.Release(Id);
    }
}
