using System.Text;

namespace SpikeCore;

/// <summary>
/// The lifecycle verdict, from the per-type counters rather than from a single pair. One complete
/// background round trip must show at least one event on the pause side and at least one on the
/// resume side; the trace probes beside it say which kinds fired, how often, and in what order, so a
/// missing resume can be attributed to a specific notification instead of guessed at.
/// </summary>
public static class LifecycleProbe
{
    /// <summary>The PASS/FAIL probe: a round trip happened, on both sides.</summary>
    public static ProbeResult RoundTrip(LifecycleTrace trace)
    {
        var paused = trace.CountOf("APPLICATION_PAUSED");
        var resumed = trace.CountOf("APPLICATION_RESUMED");
        var ok = trace.PauseSideCount >= 1 && trace.ResumeSideCount >= 1;

        var detail = new StringBuilder();
        if (!ok)
        {
            detail.Append("no complete background round trip yet (pause side ")
                .Append(trace.PauseSideCount)
                .Append(", resume side ")
                .Append(trace.ResumeSideCount)
                .Append("). Send the app to the background (App Switcher or lock screen), bring it back, ")
                .Append("then tap \"Run probes again\".");
        }
        else
        {
            detail.Append("pause side ")
                .Append(trace.PauseSideCount)
                .Append(" events, resume side ")
                .Append(trace.ResumeSideCount)
                .Append(" events");
            if (trace.PauseSideCount != trace.ResumeSideCount)
            {
                detail.Append("; ASYMMETRIC (a notification was missed or never fires on this platform)");
            }
        }

        detail.Append("; APPLICATION_PAUSED x").Append(paused)
            .Append(", APPLICATION_RESUMED x").Append(resumed);

        return new ProbeResult
        {
            Name = "lifecycle.background-roundtrip",
            Ok = ok,
            Detail = detail.ToString(),
        };
    }

    /// <summary>Diagnostic: one line per notification kind, with count and last timestamp.</summary>
    public static ProbeResult Trace(LifecycleTrace trace)
    {
        var parts = trace.Types.Select(t =>
            $"{t.Name}: x{t.Count}" + (t.Count > 0 ? $" @{t.LastUtc}" : " (never)"));

        return new ProbeResult
        {
            Name = "lifecycle.notification-trace",
            Ok = true,
            Diagnostic = true,
            Detail = string.Join("; ", parts),
        };
    }

    /// <summary>Diagnostic: the last events in order, which is what shows a missing resume.</summary>
    public static ProbeResult Order(LifecycleTrace trace)
    {
        return new ProbeResult
        {
            Name = "lifecycle.event-order",
            Ok = true,
            Diagnostic = true,
            Detail = trace.Recent.Count == 0 ? "no lifecycle events recorded" : string.Join(" | ", trace.Recent),
        };
    }
}
