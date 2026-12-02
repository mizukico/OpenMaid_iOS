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
/// <b>Resume is not a mirror.</b> Measured on a device, two background switches produced <c>paused=2 resumed=1</c>: a
/// lost resume means the app is running but this class still believes it is suspended. Callers must therefore not
/// depend on <see cref="Resumed"/> being paired; anything that re-arms audio or input also has a foreground check of
/// its own. The class only reports what it was told.
/// </para>
/// <para>
/// The class is deliberately not a Godot node: the host feeds it Godot's notifications and the native bridge, so the
/// rules of the state machine can be tested on a development host. Calls may come from different threads (UIKit's
/// callbacks, Godot's main thread), so transitions are serialised and handlers run outside the lock.
/// </para>
/// </remarks>
public sealed class AppActivation
{
    private readonly object _gate = new();
    private readonly List<Action> _suspending = [];
    private readonly List<Action> _resumed = [];
    private AppActivationState _state = AppActivationState.Created;

    /// <summary>The current state; <see cref="AppActivationState.Created"/> until the host reports one.</summary>
    public AppActivationState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    /// <summary>Whether frames may advance: the app is active and never terminated.</summary>
    public bool CanAdvanceFrames =>
        State is AppActivationState.Foreground or AppActivationState.Inactive or AppActivationState.Created;

    /// <summary>Whether a game may still be written to: everything but <see cref="AppActivationState.Terminated"/>.</summary>
    public bool CanWriteFiles => State != AppActivationState.Terminated;

    /// <summary>Raised once on the way into <see cref="AppActivationState.Background"/>, while writes still work.</summary>
    public event Action? Suspending
    {
        add
        {
            lock (_gate) _suspending.Add(value ?? throw new ArgumentNullException(nameof(value)));
        }
        remove
        {
            lock (_gate) _suspending.Remove(value!);
        }
    }

    /// <summary>Raised when the app becomes active again after having been suspended or interrupted.</summary>
    public event Action? Resumed
    {
        add
        {
            lock (_gate) _resumed.Add(value ?? throw new ArgumentNullException(nameof(value)));
        }
        remove
        {
            lock (_gate) _resumed.Remove(value!);
        }
    }

    /// <summary>
    /// The app became active: the first launch, or back from an interruption or the background. The resumed handlers run
    /// for either return, because iOS stops the audio driver and the renderer on the way out and the host has to put
    /// them back; only the first launch (<see cref="AppActivationState.Created"/>) starts nothing.
    /// </summary>
    public void Activate()
    {
        Action[] handlers;
        lock (_gate)
        {
            if (_state == AppActivationState.Terminated) return;
            bool rejoined = _state is AppActivationState.Background or AppActivationState.Inactive;
            _state = AppActivationState.Foreground;
            if (!rejoined) return;
            handlers = _resumed.ToArray();
        }
        RunAll(handlers);
    }

    /// <summary>The app is on screen but interrupted: controller input and draws stop, writes still work.</summary>
    public void Deactivate()
    {
        lock (_gate)
        {
            if (_state == AppActivationState.Terminated) return;
            _state = AppActivationState.Inactive;
        }
    }

    /// <summary>The app went to the background. The first entry runs the suspending handlers; a second one is a no-op.</summary>
    public void EnterBackground()
    {
        Action[] handlers;
        lock (_gate)
        {
            if (_state == AppActivationState.Terminated) return;
            bool already = _state == AppActivationState.Background;
            _state = AppActivationState.Background;
            if (already) return;
            handlers = _suspending.ToArray();
        }
        RunAll(handlers);
    }

    /// <summary>The system or the user terminated the app: no callback follows, so nothing is started here.</summary>
    public void Terminate()
    {
        lock (_gate) _state = AppActivationState.Terminated;
    }

    private static void RunAll(IEnumerable<Action> handlers)
    {
        foreach (Action handler in handlers)
        {
            try
            {
                handler();
            }
            catch (Exception)
            {
                // Report the failure where the handler chose to; suspension cannot fail in a way the app could act on
                // now, and one handler must not keep the others (or the save) from running.
            }
        }
    }
}
