namespace Ome.Platform.Ios;

/// <summary>What the engine reported when it was asked to start, before the UI wording is applied.</summary>
public enum EngineStartOutcome
{
    /// <summary>The engine is running and accepted the game root.</summary>
    Started,

    /// <summary>This build carries no engine image, so there is nothing to start.</summary>
    NotAvailable,

    /// <summary>The engine was present but refused or failed.</summary>
    Failed,
}

/// <summary>
/// The engine's own answer to "start on this root": an identifier the screen can show, and the technical detail a
/// failure carries. Produced by the host (which knows about the process) and turned into
/// <see cref="EngineLaunchResult"/> by <see cref="EngineLauncher"/> (which knows the wording and never throws).
/// </summary>
/// <param name="Outcome">Started, NotAvailable or Failed.</param>
/// <param name="Identifier">What identifies the started engine (AOT fact, version); empty when nothing started.</param>
/// <param name="Detail">The exception type, <c>last_error</c>, or another machine-readable reason.</param>
public readonly record struct EngineStartReport(EngineStartOutcome Outcome, string Identifier, string? Detail)
{
    /// <summary>The engine is up and took the root.</summary>
    /// <param name="identifier">What the screen shows after "引擎已启动：".</param>
    public static EngineStartReport Started(string identifier) =>
        new(EngineStartOutcome.Started, identifier ?? "", null);

    /// <summary>This build has no engine image; <paramref name="detail"/> says what the process is instead.</summary>
    /// <param name="detail">Why there is nothing to start (AOT fact, runtime, missing image).</param>
    public static EngineStartReport NotAvailable(string detail) =>
        new(EngineStartOutcome.NotAvailable, "", detail);

    /// <summary>The engine was present and failed.</summary>
    /// <param name="message">The reason, as a sentence.</param>
    /// <param name="detail">The exception type or <c>last_error</c>.</param>
    public static EngineStartReport Failed(string message, string? detail = null) =>
        new(EngineStartOutcome.Failed, message, detail);
}

/// <summary>
/// The host's <see cref="IEngineLauncher"/>: it calls the engine's start entry, turns the answer into the shell's three
/// states with the fixed wording, prints the very same result to the log, and never lets an exception out — the screen has
/// to show a reason, not crash.
/// </summary>
/// <remarks>
/// <para>
/// The wording is fixed by the shell (see <c>GameLibraryFlow</c> in the frontend's copy): the message is shown verbatim and
/// the detail in parentheses, so the launcher produces the whole sentence:
/// 「引擎已启动：&lt;id&gt;」 / 「引擎启动失败：&lt;原因&gt;（&lt;detail&gt;）」 / 「引擎未接入：…」.
/// </para>
/// <para>
/// <b>Same source for screen and log.</b> <see cref="Launch"/> builds one <see cref="EngineLaunchResult"/>, stores it in
/// <see cref="LastResult"/>, logs it and returns it: the log line the device criterion greps for is derived from the object
/// the screen shows, not from a second judgement.
/// </para>
/// </remarks>
public sealed class EngineLauncher : IEngineLauncher
{
    /// <summary>The yellow state's sentence, identical to the shell's own when no launcher is registered.</summary>
    public const string NotAvailableMessage =
        "引擎未接入：这个包只有壳，没有可启动的引擎入口（等待构建把引擎打进包里）。";

    private readonly Func<string, EngineStartReport> _start;
    private readonly Action<string>? _log;

    /// <summary>Builds a launcher over the engine's start entry.</summary>
    /// <param name="start">Starts the engine on a game root; may throw, and the launcher turns that into a failure.</param>
    /// <param name="log">Receives the one line describing each attempt (channel <c>engine</c> in the host).</param>
    public EngineLauncher(Func<string, EngineStartReport> start, Action<string>? log = null)
    {
        _start = start ?? throw new ArgumentNullException(nameof(start));
        _log = log;
    }

    /// <summary>The result of the last attempt, or null before the first one.</summary>
    public EngineLaunchResult? LastResult { get; private set; }

    /// <inheritdoc />
    public EngineLaunchResult Launch(string gameRoot)
    {
        EngineLaunchResult result;
        try
        {
            if (string.IsNullOrWhiteSpace(gameRoot))
            {
                result = EngineLaunchResult.Failed("引擎启动失败：没有给出游戏目录。", "gameRoot was empty");
            }
            else
            {
                result = Map(_start(gameRoot));
            }
        }
        catch (Exception error)
        {
            // The screen has to show a reason; an exception escaping here would leave it on the library page with nothing.
            result = EngineLaunchResult.Failed($"引擎启动失败：{error.Message}", error.GetType().Name);
        }

        LastResult = result;
        _log?.Invoke(Describe(result, gameRoot));
        return result;
    }

    /// <summary>The log line for a result; the device criterion matches its prefix.</summary>
    /// <param name="result">What the screen will show.</param>
    /// <param name="gameRoot">Where the launch was attempted.</param>
    public static string Describe(EngineLaunchResult result, string gameRoot) => result.Status switch
    {
        EngineLaunchStatus.Started => $"launch=started id={result.Message} root={gameRoot}",
        EngineLaunchStatus.NotAvailable => $"launch=not-available detail={result.Detail ?? "<none>"} root={gameRoot}",
        _ => $"launch=failed message={result.Message} detail={result.Detail ?? "<none>"} root={gameRoot}",
    };

    private static EngineLaunchResult Map(EngineStartReport report) => report.Outcome switch
    {
        EngineStartOutcome.Started => EngineLaunchResult.Started($"引擎已启动：{report.Identifier}"),
        EngineStartOutcome.NotAvailable => EngineLaunchResult.NotAvailable(NotAvailableMessage),
        _ => EngineLaunchResult.Failed($"引擎启动失败：{report.Identifier}", report.Detail),
    };
}

/// <summary>
/// Installs a launcher into <see cref="EngineLaunchBridge"/> and takes it out again, without clobbering a newer one.
/// </summary>
/// <remarks>
/// The host installs one when it starts and disposes it when it stops. Disposing is idempotent, and a dispose after a
/// newer install leaves the newer launcher in place (the registration only clears the slot if it still owns it).
/// </remarks>
public sealed class EngineLaunchRegistration : IDisposable
{
    private readonly IEngineLauncher _launcher;
    private readonly IEngineLauncher? _previous;
    private readonly bool _noop;
    private bool _disposed;

    private EngineLaunchRegistration(IEngineLauncher launcher, IEngineLauncher? previous, bool noop = false)
    {
        _launcher = launcher;
        _previous = previous;
        _noop = noop;
    }

    /// <summary>Puts <paramref name="launcher"/> in the slot and remembers what was there.</summary>
    /// <param name="launcher">The host's launcher.</param>
    /// <returns>The registration, whose disposal removes it.</returns>
    public static EngineLaunchRegistration Install(IEngineLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        // Installing the same launcher twice is the host starting twice: the second registration owns nothing, so
        // disposing either one cannot take the other's slot away.
        if (ReferenceEquals(EngineLaunchBridge.Current, launcher))
            return new EngineLaunchRegistration(launcher, previous: null, noop: true);
        IEngineLauncher? previous = EngineLaunchBridge.Current;
        EngineLaunchBridge.Current = launcher;
        return new EngineLaunchRegistration(launcher, previous);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_noop) return;
        if (ReferenceEquals(EngineLaunchBridge.Current, _launcher))
            EngineLaunchBridge.Current = _previous;
    }
}
