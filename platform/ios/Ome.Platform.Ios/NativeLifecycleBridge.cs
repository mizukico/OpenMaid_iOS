using System.Runtime.InteropServices;

namespace Ome.Platform.Ios;

/// <summary>The lifecycle moments a native hook can report, numbered for the C entry point.</summary>
public enum NativeLifecycleEvent
{
    /// <summary><c>applicationDidEnterBackground</c>: the suspension window starts here.</summary>
    DidEnterBackground = 1,

    /// <summary><c>applicationWillEnterForeground</c>.</summary>
    WillEnterForeground = 2,

    /// <summary><c>applicationDidBecomeActive</c>.</summary>
    DidBecomeActive = 3,

    /// <summary><c>applicationWillResignActive</c>: a call, the app switcher, Control Centre.</summary>
    WillResignActive = 4,

    /// <summary><c>applicationWillTerminate</c>: only when iOS chooses to tell us.</summary>
    WillTerminate = 5,
}

/// <summary>
/// The native lifecycle mount point: an Objective-C hook calls one C function, which drives the state machine and the
/// suspension flush.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a native hook at all.</b> The measured behaviour is that Godot's resumed/paused pair is asymmetric (two
/// background switches gave <c>paused=2 resumed=1</c>), so the port cannot treat the pair as the truth. iOS's own
/// <c>UIApplication</c> notifications fire on the app delegate every time; the bridge registers for them in
/// Objective-C and reports them here, where the same idempotent flush runs. The mount point stays swappable: Godot's
/// paused notification still drives the same flush, so the port works before the native side is wired and after.
/// </para>
/// <para>
/// <b>How the call arrives.</b> <c>[UnmanagedCallersOnly(EntryPoint = "ome_ios_lifecycle_event")]</c> exports a plain C
/// symbol from the NativeAOT static-linked binary (no JIT, no runtime host needed). <c>native/ome_lifecycle_bridge.mm</c>
/// declares and calls it. Calling <see cref="Install"/> at startup keeps the export alive through trimming and shows
/// the layout in the log.
/// </para>
/// <para>
/// The handler runs on the thread iOS called us on, inside the suspension window, so it must be quick: it flips the
/// state machine and asks the flush for one pass. Anything slower belongs in the flush's steps.
/// </para>
/// </remarks>
public static class NativeLifecycleBridge
{
    /// <summary>The C symbol <c>native/ome_lifecycle_bridge.mm</c> calls.</summary>
    public const string EntryPoint = "ome_ios_lifecycle_event";

    private static AppActivation? _activation;
    private static SuspensionFlush? _flush;
    private static Action<LogLevel, string>? _log;

    /// <summary>Whether a bridge has been installed (the native side may still be unwired).</summary>
    public static bool IsInstalled => _activation is not null;

    /// <summary>
    /// Points the bridge at this process's state machine and flush. Called once from the host's startup, next to
    /// <c>IosHost.Start</c>; calling it twice replaces the targets rather than stacking them.
    /// </summary>
    public static void Install(AppActivation activation, SuspensionFlush flush,
                               Action<LogLevel, string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(activation);
        ArgumentNullException.ThrowIfNull(flush);
        _activation = activation;
        _flush = flush;
        _log = log;
        _log?.Invoke(LogLevel.Info, $"native lifecycle bridge installed ({EntryPoint}); "
                                    + "Godot's paused notification remains a second source");
    }

    /// <summary>
    /// The C entry point. Never throws: an exception crossing back into Objective-C would abort inside UIKit.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = EntryPoint)]
    public static void OnNativeEvent(int kind)
    {
        try
        {
            Handle(kind);
        }
        catch (Exception error)
        {
            _log?.Invoke(LogLevel.Warning, $"native lifecycle event {kind} failed: {error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>The mapping, separated from the export so it can be tested and called from managed code.</summary>
    internal static void Handle(int kind)
    {
        AppActivation? activation = _activation;
        SuspensionFlush? flush = _flush;
        if (activation is null || flush is null) return;

        switch ((NativeLifecycleEvent)kind)
        {
            case NativeLifecycleEvent.DidEnterBackground:
                // The one moment with a bounded window: save before iOS takes the process away.
                activation.EnterBackground();
                flush.Request("native.didEnterBackground");
                break;
            case NativeLifecycleEvent.WillResignActive:
                activation.Deactivate();
                // Also a safe moment to write: a call or the app switcher may end in a kill without a background entry.
                flush.Request("native.willResignActive");
                break;
            case NativeLifecycleEvent.WillEnterForeground:
            case NativeLifecycleEvent.DidBecomeActive:
                activation.Activate();
                break;
            case NativeLifecycleEvent.WillTerminate:
                flush.Request("native.willTerminate");
                activation.Terminate();
                break;
        }
    }
}
