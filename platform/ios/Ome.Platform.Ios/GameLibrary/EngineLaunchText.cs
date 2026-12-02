namespace Ome.Platform.Ios;

/// <summary>
/// The one place the engine-launch sentences are written: the screen shows exactly these strings, the log line is derived
/// from the same result, and the shell's copy for "no launcher registered" is <see cref="NotAvailable"/> rather than a
/// second literal.
/// </summary>
/// <remarks>
/// <para>
/// Four states were fixed by the shell design and must not drift: green 「引擎已启动：&lt;id&gt;」, red
/// 「引擎启动失败：&lt;原因&gt;（&lt;detail&gt;）」, yellow <see cref="NotAvailable"/>, and the import guidance (that one lives in the
/// shell, not here). Before this type the same sentence was assembled in three places (launcher, log line, UI), which is
/// how two of them can disagree.
/// </para>
/// <para>
/// <b>The log line is the judging form.</b> <see cref="LogLine"/> carries <c>launch=</c>, <c>session=</c> and
/// <c>attempt=</c> so a reader can take the <b>last</b> attempt in the <b>last</b> session instead of matching any line
/// anywhere in a log that appends across launches.
/// </para>
/// </remarks>
public static class EngineLaunchText
{
    /// <summary>The yellow sentence: this build has no engine entry point. The shell uses the same constant.</summary>
    public const string NotAvailable = "引擎未接入：这个包只有壳，没有可启动的引擎入口（等待构建把引擎打进包里）。";

    /// <summary>The green sentence: the engine is loaded and took this root.</summary>
    /// <param name="identifier">The engine-side evidence: AOT fact, entry point, runtime and the root's name.</param>
    public static string Started(string identifier) => $"引擎已启动：{identifier}";

    /// <summary>The red sentence: the engine was present and refused or failed.</summary>
    /// <param name="reason">What went wrong, in words.</param>
    public static string Failed(string reason) => $"引擎启动失败：{reason}";

    /// <summary>Exactly what the screen shows: the message, plus the detail in parentheses when there is one.</summary>
    /// <param name="result">What the launcher returned.</param>
    public static string Display(EngineLaunchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Detail is { Length: > 0 } ? $"{result.Message}（{result.Detail}）" : result.Message;
    }

    /// <summary>
    /// The log line for one attempt: the tokens a strict reader needs first (<c>launch=</c>, <c>session=</c>,
    /// <c>attempt=</c>), then the free text.
    /// </summary>
    /// <param name="result">What the screen shows.</param>
    /// <param name="gameRoot">Where the attempt happened.</param>
    /// <param name="session">The app session's identifier.</param>
    /// <param name="attempt">1-based number of the attempt inside this session.</param>
    public static string LogLine(EngineLaunchResult result, string gameRoot, string session, int attempt)
    {
        ArgumentNullException.ThrowIfNull(result);
        string status = result.Status switch
        {
            EngineLaunchStatus.Started => "started",
            EngineLaunchStatus.NotAvailable => "not-available",
            _ => "failed",
        };
        string detail = result.Detail is { Length: > 0 } ? $" detail={result.Detail}" : "";
        return $"launch={status} session={session} attempt={attempt} message={result.Message}{detail} root={gameRoot}";
    }

    /// <summary>The line that proves the app reached its own <c>Main</c> after the engine entry ran.</summary>
    /// <param name="session">The app session's identifier.</param>
    public static string MainEntered(string session) => $"main=entered session={session}";
}

/// <summary>
/// The identifier of this app session. One per process launch: it groups the startup lines, the boot markers and every
/// <c>launch=</c> line, so a reader can tell "the session that started the engine" from an older one in the same file.
/// </summary>
public static class EngineLaunchSession
{
    private static string? _id;

    /// <summary>This process's session id, e.g. <c>20261202T122045Z</c>; stable for the process.</summary>
    public static string Id => _id ??= DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Sets the id explicitly (tests, or a host that already has one).</summary>
    /// <param name="id">The new id; empty restores the timestamp form.</param>
    public static void Use(string? id) => _id = string.IsNullOrWhiteSpace(id) ? null : id;
}
