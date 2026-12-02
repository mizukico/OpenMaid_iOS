using System.Diagnostics;

namespace SpikeCore;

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
