using System.Diagnostics;

namespace SpikeCore;

/// <summary>
/// A probe's own answer: whether it holds, and the line that says what was seen. The alternative — throwing to mean
/// "failed" — turns a finding the report should explain into an exception string, so probes that can judge themselves
/// answer with this instead.
/// </summary>
public readonly record struct ProbeVerdict(bool Ok, string Detail);

/// <summary>Shared timing and error wrapping for the probes.</summary>
public static class Probes
{
    /// <summary>Runs a probe that must succeed and records how long it took.</summary>
    public static ProbeResult Timed(string name, Func<string> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var detail = body();
            watch.Stop();
            return new ProbeResult { Name = name, Ok = true, Detail = detail, ElapsedMs = watch.ElapsedMilliseconds };
        }
        catch (Exception ex)
        {
            watch.Stop();
            return new ProbeResult
            {
                Name = name,
                Ok = false,
                Detail = $"EXCEPTION {ex.GetType().Name}: {ex.Message}",
                ElapsedMs = watch.ElapsedMilliseconds,
            };
        }
    }

    /// <summary>
    /// Runs a probe that judges itself: it returns <see cref="ProbeVerdict"/> for both outcomes, so a failure reads as a
    /// finding ("no .pck in /path") rather than as an exception. An unexpected throw is still caught and reported.
    /// </summary>
    public static ProbeResult TimedVerdict(string name, Func<ProbeVerdict> body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(body);
        var watch = Stopwatch.StartNew();
        try
        {
            ProbeVerdict verdict = body();
            watch.Stop();
            return new ProbeResult
            {
                Name = name,
                Ok = verdict.Ok,
                Detail = verdict.Detail,
                ElapsedMs = watch.ElapsedMilliseconds,
            };
        }
        catch (Exception ex)
        {
            watch.Stop();
            return new ProbeResult
            {
                Name = name,
                Ok = false,
                Detail = $"EXCEPTION {ex.GetType().Name}: {ex.Message}",
                ElapsedMs = watch.ElapsedMilliseconds,
            };
        }
    }

    /// <summary>
    /// Runs a probe that only records behaviour (a capability the platform may or may not have).
    /// It never fails the run: the recorded answer is the result.
    /// </summary>
    public static ProbeResult TimedDiagnostic(string name, Func<string> body)
    {
        var result = Timed(name, body);
        return new ProbeResult
        {
            Name = result.Name,
            Ok = true,
            Diagnostic = true,
            Detail = result.Detail,
            ElapsedMs = result.ElapsedMs,
        };
    }
}
