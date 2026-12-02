namespace SpikeCore;

/// <summary>
/// Did the app survive being sent to the background and coming back? The counters come from the
/// engine's pause/resume notifications, so this probe fails until the tester actually performs the
/// round trip — a run that never backgrounded proves nothing, and saying so is the point.
/// </summary>
public static class LifecycleProbe
{
    public static ProbeResult Run(int paused, int resumed)
    {
        var ok = paused >= 1 && resumed >= 1;
        var detail = ok
            ? $"paused x{paused}, resumed x{resumed}: the app came back from the background and the probes still run"
            : $"paused x{paused}, resumed x{resumed}: no background round trip recorded yet. " +
              "Send the app to the background (App Switcher or lock the screen), bring it back to the " +
              "foreground, then tap \"Run probes again\".";

        return new ProbeResult
        {
            Name = "lifecycle.background-roundtrip",
            Ok = ok,
            Detail = detail,
        };
    }
}
