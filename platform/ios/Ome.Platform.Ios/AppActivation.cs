namespace Ome.Platform.Ios;

/// <summary>Where the app is in iOS's lifecycle. Only <see cref="Foreground"/> may run the game loop.</summary>
public enum AppActivationState
{
    /// <summary>The type exists; the app has not been told anything yet.</summary>
    Created,

    /// <summary>Running and drawing: the only state in which frames advance.</summary>
    Foreground,

    /// <summary>Still on screen but interrupted (a call, Control Centre, the app switcher): frames stop.</summary>
    Inactive,

    /// <summary>Suspended: frames stopped, the system may kill the app without another callback.</summary>
    Background,

    /// <summary>Terminated by the system or the user.</summary>
    Terminated,
}

/// <summary>
/// The app's lifecycle state, and the two moments the port has to act on.
/// </summary>
/// <remarks>
/// <para>
/// iOS sends a state change before it takes anything away: on the way to <see cref="AppActivationState.Background"/>
/// the app gets a short window to finish writing, and after it the process may be killed without another callback. So
/// <see cref="Suspending"/> runs while writes still work, and everything that matters (an in-progress save, a log
/// buffer) goes to disk there. <see cref="Resumed"/> runs after the app is active again, and the host restarts the
/// clock, the audio devices and input from it.
/// </para>
/// <para>
/// The class is deliberately not a Godot node: the host feeds it Godot's notifications, so the rules of the state
/// machine can be tested on a development host.
/// </para>
/// </remarks>
public sealed class AppActivation
{
    private readonly List<Action> _suspending = [];
    private readonly List<Action> _resumed = [];

    /// <summary>The current state; <see cref="AppActivationState.Created"/> until the host reports one.</summary>
    public AppActivationState State { get; private set; } = AppActivationState.Created;

    /// <summary>Whether frames may advance: the app is active and never terminated.</summary>
    public bool CanAdvanceFrames =>
        State is AppActivationState.Foreground or AppActivationState.Inactive or AppActivationState.Created;    /// <summary>Whether a game may still be written to: everything but <see cref="AppActivationState.Terminated"/>.</summary>
    public bool CanWriteFiles => State != AppActivationState.Terminated;

    /// <summary>Raised once on the way into <see cref="AppActivationState.Background"/>, while writes still work.</summary>
    public event Action? Suspending
    {
        add => _suspending.Add(value ?? throw new ArgumentNullException(nameof(value)));
        remove => _suspending.Remove(value!);
    }

    /// <summary>Raised when the app becomes active again after having been suspended.</summary>
    public event Action? Resumed
    {
        add => _resumed.Add(value ?? throw new ArgumentNullException(nameof(value)));
        remove => _resumed.Remove(value!);
    }

    /// <summary>
    /// The app became active: the first launch, or back from an interruption or the background. The resumed handlers run
    /// for either return, because iOS stops the audio driver and the renderer on the way out and the host has to put
    /// them back; only the first launch (<see cref="AppActivationState.Created"/>) starts nothing.
    /// </summary>
    public void Activate()
    {
        if (State == AppActivationState.Terminated) return;
        bool rejoined = State is AppActivationState.Background or AppActivationState.Inactive;
        State = AppActivationState.Foreground;
        if (!rejoined) return;
        foreach (Action handler in _resumed.ToArray()) handler();
    }

    /// <summary>The app is on screen but interrupted: controller input and draws stop, writes still work.</summary>
    public void Deactivate()
    {
        if (State == AppActivationState.Terminated) return;
        State = AppActivationState.Inactive;
    }

    /// <summary>The app went to the background. The first entry runs the suspending handlers; a second one is a no-op.</summary>
    public void EnterBackground()
    {
        if (State == AppActivationState.Terminated) return;
        bool already = State == AppActivationState.Background;
        State = AppActivationState.Background;
        if (already) return;
        foreach (Action handler in _suspending.ToArray())
        {
            // One handler's failure must not keep the others, or the flush a save needs, from running.
            try
            {
                handler();
            }
            catch (Exception)
            {
                // Reported by the handler itself; suspension cannot fail in a way the app could act on now.
            }
        }
    }

    /// <summary>The system or the user terminated the app: no callback follows, so nothing is started here.</summary>
    public void Terminate() => State = AppActivationState.Terminated;
}
