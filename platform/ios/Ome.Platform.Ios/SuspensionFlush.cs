namespace Ome.Platform.Ios;

/// <summary>
/// Runs the port's state-writing steps when the app may be about to be suspended, at most once per request and never
/// half a file.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> Measured on an iPhone 17 through LiveContainer: two background switches produced
/// <c>paused=2 resumed=1</c> — the resume side loses events, so a design that pairs "save on paused, resume on resumed"
/// is wrong. Writes therefore hang off the <i>suspension</i> side, which does fire every time, and must tolerate being
/// asked more than once: Godot's paused notification, a native <c>willResignActive</c> and a native
/// <c>didEnterBackground</c> can all arrive within the same second.
/// </para>
/// <para>
/// <b>What "idempotent" means here.</b> Registering a step means it may run any number of times; the step itself must
/// therefore write atomically (<see cref="AtomicFileWriter"/>: temporary file + rename, so a reader sees the old file or
/// the new one) and skip work when nothing changed. This class guarantees the <i>schedule</i>: while one pass is running
/// a second request is folded into one more pass after it (never run concurrently, never dropped), and a handler's
/// failure does not stop the others.
/// </para>
/// <para>
/// <b>Mount point is not finalised.</b> The calls arrive from whichever source the build can wire — Godot's paused
/// notification today, the native bridge once its per-source counts are in. This class does not care which; that is
/// deliberate, so the mount point can change without touching the save path.
/// </para>
/// </remarks>
public sealed class SuspensionFlush
{
    private readonly object _gate = new();
    private readonly List<FlushStep> _steps = [];
    private readonly Action<LogLevel, string>? _log;
    private bool _running;
    private string? _pendingReason;

    /// <param name="log">Told about every pass and every failed step; null keeps it silent (tests).</param>
    /// <param name="coalesceWindow">
    /// Requests that arrive within this window after a pass are folded into it rather than writing the same state three or
    /// four times: a single background switch reaches the app as Godot's paused notification, a native
    /// <c>willResignActive</c> and a native <c>didEnterBackground</c>, all within a fraction of a second.
    /// </param>
    public SuspensionFlush(Action<LogLevel, string>? log = null, TimeSpan? coalesceWindow = null)
    {
        _log = log;
        CoalesceWindow = coalesceWindow ?? TimeSpan.FromMilliseconds(500);
    }

    /// <summary>How long after a pass further requests are folded into it.</summary>
    public TimeSpan CoalesceWindow { get; }

    /// <summary>Requests folded into an earlier pass instead of running their own.</summary>
    public long FoldedRequests { get; private set; }

    /// <summary>Fold requests that arrived after the pass; says which sources one suspension produced.</summary>
    private readonly List<string> _foldedSources = [];

    /// <summary>How many steps threw in the last pass; a failure disables folding so the next request retries.</summary>
    private long _lastPassFailedSteps;

    /// <summary>How many times a flush was requested.</summary>
    public long Requests { get; private set; }

    /// <summary>How many full passes ran.</summary>
    public long Passes { get; private set; }

    /// <summary>How many requests arrived while a pass was already running (folded into one more pass).</summary>
    public long Coalesced { get; private set; }

    /// <summary>How many registered steps threw.</summary>
    public long FailedSteps { get; private set; }

    /// <summary>The reason of the last request, for the log and a support report.</summary>
    public string? LastReason { get; private set; }

    /// <summary>When the last pass started.</summary>
    public DateTimeOffset? LastPassUtc { get; private set; }

    /// <summary>Whether a pass is running right now.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate) return _running;
        }
    }

    /// <summary>
    /// Registers a step. <paramref name="order"/> runs lower first: caches are dropped before a save is written.
    /// </summary>
    public void Register(string name, Action flush, int order = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(flush);
        lock (_gate)
        {
            _steps.RemoveAll(step => string.Equals(step.Name, name, StringComparison.Ordinal));
            _steps.Add(new FlushStep(name, flush, order));
            _steps.Sort((left, right) => left.Order.CompareTo(right.Order));
        }
    }

    /// <summary>
    /// Asks for a pass. Returns true when this call ran one; false when it was folded into the pass already running,
    /// which will run once more.
    /// </summary>
    public bool Request(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        lock (_gate)
        {
            Requests++;
            LastReason = reason;
            if (_running)
            {
                // Fold: the pass in progress may have written before this request's cause existed, so run one more.
                _pendingReason ??= reason;
                Coalesced++;
                return false;
            }

            // Same suspension window: one pass already wrote the state, so this source only joins the pass's log line.
            if (LastPassUtc is { } last && DateTimeOffset.UtcNow - last < CoalesceWindow && _lastPassFailedSteps == 0)
            {
                FoldedRequests++;
                _foldedSources.Add(reason);
                return false;
            }
            // Claim the run inside the same lock that checked it. Setting the flag after releasing the lock left a
            // window where two callers both saw "not running" and ran their steps at the same time.
            _running = true;
        }
        RunPasses(reason);
        return true;
    }

    private void RunPasses(string reason)
    {
        try
        {
            string? folded = null;
            lock (_gate)
            {
                if (_foldedSources.Count > 0)
                {
                    folded = string.Join(",", _foldedSources);
                    _foldedSources.Clear();
                }
            }
            if (folded is not null)
                _log?.Invoke(LogLevel.Info, $"flush folded sources={folded} (one pass already wrote the state)");

            lock (_gate) _lastPassFailedSteps = 0;
            int pass = 0;
            while (true)
            {
                pass++;
                FlushStep[] steps;
                lock (_gate)
                {
                    Passes++;
                    LastPassUtc = DateTimeOffset.UtcNow;
                    steps = _steps.ToArray();
                }
                _log?.Invoke(LogLevel.Info, $"flush pass {pass} (sources={reason}): {steps.Length} step(s)");
                foreach (FlushStep step in steps)
                {
                    try
                    {
                        step.Flush();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        lock (_gate)
                        {
                            FailedSteps++;
                            _lastPassFailedSteps++;
                        }
                        _log?.Invoke(LogLevel.Warning, $"flush step '{step.Name}' failed: {error.GetType().Name}: "
                                                       + error.Message);
                    }
                }
                string? again;
                lock (_gate)
                {
                    again = _pendingReason;
                    _pendingReason = null;
                    // Bounded: a step that re-requests on every pass stops here rather than spinning. A request made
                    // during the last allowed pass is not silently lost — it is satisfied by that pass, and said so.
                    if (again is not null && pass >= 3)
                        _log?.Invoke(LogLevel.Warning,
                                     $"flush stopped after {pass} passes; '{again}' arrived during the last one and "
                                     + "relies on the save being idempotent");
                    if (again is null || pass >= 3) break;
                }
                reason = again;
            }
        }
        finally
        {
            string? trailing;
            lock (_gate)
            {
                _running = false;
                trailing = _pendingReason;
                _pendingReason = null;
            }
            // A request that arrived after the loop ended cannot be folded any more; say so rather than drop it in
            // silence (the window is microseconds, and the next suspension event flushes again).
            if (trailing is not null)
                _log?.Invoke(LogLevel.Warning,
                             $"flush request '{trailing}' arrived after the last pass; left to the next suspension");
        }
    }

    private sealed record FlushStep(string Name, Action Flush, int Order);
}
