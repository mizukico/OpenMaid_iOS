namespace SpikeCore;

/// <summary>
/// One check the spike ran and what it observed. Plain data only, so the report goes through
/// source-generated JSON on iOS AOT without reflection.
/// </summary>
public sealed class ProbeResult
{
    /// <summary>Stable identifier, for example <c>file.write-read-delete</c>.</summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// True when the check behaved as the platform must behave. Diagnostic probes always report
    /// true here: they record what the runtime supports rather than asserting a requirement.
    /// </summary>
    public bool Ok { get; init; }

    /// <summary>
    /// True for a probe that only records behaviour (reflection JSON, dynamic code, writing into the
    /// app bundle). A diagnostic probe never fails the run.
    /// </summary>
    public bool Diagnostic { get; init; }

    /// <summary>What was seen, one line, ASCII.</summary>
    public string Detail { get; init; } = "";

    public long ElapsedMs { get; init; }
}
