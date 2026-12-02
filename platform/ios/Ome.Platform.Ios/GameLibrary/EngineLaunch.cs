namespace Ome.Platform.Ios;

/// <summary>How an attempt to start the engine ended.</summary>
public enum EngineLaunchStatus
{
    /// <summary>The engine accepted the game root and started.</summary>
    Started,

    /// <summary>The engine, or the path to it, failed; <c>Message</c> and <c>Detail</c> say why.</summary>
    Failed,

    /// <summary>No engine is wired into this build (or it does not implement the entry point).</summary>
    NotAvailable,
}

/// <summary>The outcome of one launch attempt: what happened, what to tell the player, and the raw detail.</summary>
/// <param name="Status">Started / Failed / NotAvailable.</param>
/// <param name="Message">One line for the screen; never empty.</param>
/// <param name="Detail">The exception type or <c>last_error</c>, when there is one.</param>
public sealed record EngineLaunchResult(EngineLaunchStatus Status, string Message, string? Detail = null)
{
    /// <summary>A successful start.</summary>
    /// <param name="message">What to show, e.g. the game id that started.</param>
    /// <returns>A Started result.</returns>
    public static EngineLaunchResult Started(string message) => new(EngineLaunchStatus.Started, message);

    /// <summary>A failed start. The message is shown as-is; the detail carries the exception type or last error.</summary>
    /// <param name="message">What went wrong, for the player.</param>
    /// <param name="detail">The exception type, <c>last_error</c>, or another machine-readable reason.</param>
    /// <returns>A Failed result.</returns>
    public static EngineLaunchResult Failed(string message, string? detail = null) =>
        new(EngineLaunchStatus.Failed, message, detail);

    /// <summary>No engine entry point exists in this build.</summary>
    /// <param name="message">What to show, e.g. "引擎未接入".</param>
    /// <returns>A NotAvailable result.</returns>
    public static EngineLaunchResult NotAvailable(string message) =>
        new(EngineLaunchStatus.NotAvailable, message);
}

/// <summary>
/// The engine entry point the UI calls after the player picks a game. Implemented by the host layer; the UI only
/// sees this interface, so it can be exercised on a desktop with a fake and still says "引擎未接入" when the build
/// carries no engine.
/// </summary>
public interface IEngineLauncher
{
    /// <summary>Starts the engine on one game directory.</summary>
    /// <param name="gameRoot">The directory the import check accepted.</param>
    /// <returns>What happened; implementations must not throw for an ordinary failure.</returns>
    EngineLaunchResult Launch(string gameRoot);
}

/// <summary>
/// Where the host layer registers its <see cref="IEngineLauncher"/>. The shell reads it; a test sets a fake.
/// </summary>
/// <remarks>
/// A static slot, not a service container: the shell scene and the host start in one process on the device, and a
/// missing registration is a legitimate state (<see cref="EngineLaunchStatus.NotAvailable"/>), not an error.
/// </remarks>
public static class EngineLaunchBridge
{
    /// <summary>The registered launcher, or <c>null</c> when this build has no engine entry point.</summary>
    public static IEngineLauncher? Current { get; set; }
}
