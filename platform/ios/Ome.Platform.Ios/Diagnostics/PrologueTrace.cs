namespace Ome.Platform.Ios.Diagnostics;

/// <summary>The six beats the prologue chain must pass, in the order a report reads them.</summary>
public enum PrologueCheckpoint
{
    /// <summary>The prologue's first script was loaded.</summary>
    ScriptLoad,

    /// <summary>Its text decoded (GBK on the target data).</summary>
    TextDecode,

    /// <summary>Its pictures loaded (the 0x1f9 path).</summary>
    TextureLoad,

    /// <summary>A font resolved for the text.</summary>
    FontResolve,

    /// <summary>A frame was drawn.</summary>
    Draw,

    /// <summary>Audio started.</summary>
    AudioStart,
}

/// <summary>
/// The prologue's runtime facts, as stable machine-readable lines: the TITLE→prologue jump's actual target script, the value
/// behind <c>set-texture</c>'s global 12613 and the picture it resolves to, the <c>id=43 → SO020A.AGF</c> cross-check, and the
/// six checkpoints in order.
/// </summary>
/// <remarks>
/// <para>
/// These are the two points the static analysis could not answer (`#W100`/`#W105`): global 1481 is written only by TITLE's
/// DEBUGADV entries, and global 12613 has no static writer at all, so both only exist at run time. The lines are emitted
/// once per round (startup and the prologue's first frame), not continuously: the prologue is a boot problem, and a log that
/// prints every frame would both slow the thing it measures and hide the interesting first lines.
/// </para>
/// <para>
/// <b>Every line carries the session id</b> so a device log that appends across launches still says which boot the facts
/// belong to. The text is deliberately free of decoration: a report greps <c>jump target=</c>, <c>texture-global value=</c>,
/// <c>set-texture id=43</c> or <c>checkpoint=</c>.
/// </para>
/// </remarks>
public sealed class PrologueTrace
{
    /// <summary>The global the TITLE→prologue jump reads (the only four writers are TITLE's DEBUGADV entries).</summary>
    public const int JumpGlobal = 1481;

    /// <summary>The global <c>set-texture</c> reads, with no static writer in the whole data set.</summary>
    public const int TextureGlobalId = 12613;

    /// <summary>The pack the prologue's first picture comes from.</summary>
    public const int ExpectedTexturePack = 0;

    /// <summary>The id <c>set-texture</c> uses for the prologue's first picture.</summary>
    public const int ExpectedTextureId = 43;

    /// <summary>The picture <c>id=43</c> must resolve to.</summary>
    public const string ExpectedTextureName = "SO020A.AGF";

    private readonly Action<LogLevel, string>? _log;
    private readonly HashSet<PrologueCheckpoint> _reported = [];

    /// <summary>Creates the trace over a log sink (the host writes channel <c>prologue</c>).</summary>
    /// <param name="log">Receives each line with its level: info, except a failed cross-check or a failed checkpoint.</param>
    /// <param name="session">The app session id; defaults to <see cref="EngineLaunchSession.Id"/>.</param>
    public PrologueTrace(Action<LogLevel, string>? log = null, string? session = null)
    {
        _log = log;
        Session = string.IsNullOrWhiteSpace(session) ? EngineLaunchSession.Id : session;
    }

    /// <summary>The session id every line carries.</summary>
    public string Session { get; }

    /// <summary>Whether the jump line has been written.</summary>
    public bool JumpLogged { get; private set; }

    /// <summary>How many checkpoint lines were written in the current round.</summary>
    public int CheckpointsLogged { get; private set; }

    /// <summary>
    /// Logs the jump's real target. <paramref name="targetScript"/> null means the engine reported an unresolved call-script
    /// id, which is itself the answer to "where does TITLE go".
    /// </summary>
    /// <remarks>
    /// <b>Optional attribution.</b> <c>from=</c> is only written when the observation knows where the jump came from: a
    /// shell that can only see the script entry (Godot's <c>GodotTraceSink.LatestStep</c>) writes the target alone, and a
    /// reader must not treat the missing field as a failure. When the caller does know — the VM dispatched a call-script
    /// for global 1481 — it passes <c>from: "global:1481"</c>.
    /// </remarks>
    /// <param name="targetScript">The script the VM actually entered, or null when it could not resolve one.</param>
    /// <param name="callId">The call-script id the VM dispatched, when known.</param>
    /// <param name="from">The attribution, e.g. <c>global:1481</c>; null writes no <c>from=</c> field.</param>
    /// <returns>Whether a target was resolved.</returns>
    public bool Jump(string? targetScript, long? callId = null, string? from = null)
    {
        JumpLogged = true;
        string id = callId is null ? "" : $" id=0x{callId.Value:x}";
        string attribution = string.IsNullOrWhiteSpace(from) ? "" : $" from={from}";
        string target = string.IsNullOrWhiteSpace(targetScript) ? "unresolved" : targetScript;
        Write(LogLevel.Info, $"session={Session} jump target={target}{attribution}{id}");
        return !string.IsNullOrWhiteSpace(targetScript);
    }

    /// <summary>
    /// Logs the value the texture global held and what it resolved to. Both are recorded even when the name is unknown: the
    /// value alone tells us whether 12613 carries an id or garbage.
    /// </summary>
    /// <param name="value">The global's value at the moment <c>set-texture</c> ran.</param>
    /// <param name="resolved">The resource the value resolved to, or null when it resolved to nothing.</param>
    public void TextureGlobal(long value, string? resolved)
    {
        string name = string.IsNullOrWhiteSpace(resolved) ? "unresolved" : resolved;
        Write(LogLevel.Info, $"session={Session} texture-global value={value} resolved={name}");
    }

    /// <summary>
    /// The cross-check that makes the prologue's first picture provable: <c>set-texture</c> pack 0, id 43 must resolve to
    /// <see cref="ExpectedTextureName"/>. A mismatch is an error-level line, not a note.
    /// </summary>
    /// <param name="pack">The picture's pack.</param>
    /// <param name="id">The picture's id inside the pack.</param>
    /// <param name="resolved">The name the engine resolved, or null.</param>
    /// <returns>Whether it matched.</returns>
    public bool VerifySetTexture(int pack, int id, string? resolved)
    {
        if (pack == ExpectedTexturePack && id == ExpectedTextureId)
        {
            bool matched = string.Equals(resolved, ExpectedTextureName, StringComparison.OrdinalIgnoreCase);
            if (matched)
            {
                Write(LogLevel.Info, $"session={Session} set-texture id={id} -> {ExpectedTextureName}");
            }
            else
            {
                Write(LogLevel.Error,
                      $"session={Session} set-texture id={id} -> {(string.IsNullOrWhiteSpace(resolved) ? "unresolved" : resolved)}"
                      + $" (expected {ExpectedTextureName})");
            }

            return matched;
        }

        Write(LogLevel.Info,
              $"session={Session} set-texture pack={pack} id={id} -> {resolved ?? "unresolved"}");
        return true;
    }

    /// <summary>The script the prologue's first sentence lives in.</summary>
    public const string FirstScript = "SC0000.BIN";

    /// <summary>The opcode that shows the first sentence (<c>show-text</c> family).</summary>
    public const long FirstOpcode = 0xFF7;

    /// <summary>Where that instruction sits in <c>SC0000.BIN</c>.</summary>
    public const long FirstInstructionOffset = 0x37410;

    /// <summary>The sentence the first frame must show.</summary>
    public const string FirstSentence = "……令人压抑的风在呼啸着。";

    /// <summary>
    /// Logs the prologue's first text: the script, the instruction's opcode and offset, and how many characters went to the
    /// screen. This is the line the "did the AGE script really run" question is answered from — a started engine with no such
    /// line means the script never reached its first <c>show-text</c>.
    /// </summary>
    /// <param name="script">The script that produced the text.</param>
    /// <param name="opcode">The instruction's opcode.</param>
    /// <param name="offset">The instruction's offset inside the script.</param>
    /// <param name="chars">How many characters were shown (0 or less means nothing reached the screen).</param>
    /// <returns>Whether this is the documented first sentence (script, opcode and offset all match) and it has text.</returns>
    public bool FirstText(string script, long opcode, long offset, int chars)
    {
        bool isFirst = string.Equals(script, FirstScript, StringComparison.OrdinalIgnoreCase)
                       && opcode == FirstOpcode
                       && offset == FirstInstructionOffset;
        string level = chars > 0 ? "ok" : "empty";
        Write(chars > 0 ? LogLevel.Info : LogLevel.Warning,
              $"session={Session} first-text script={script} opcode=0x{opcode:x} at=0x{offset:x} chars={chars} "
              + $"sentence=\"{FirstSentence}\" {(isFirst ? "documented-first" : "other")} {level}");
        return isFirst && chars > 0;
    }

    /// <summary>Writes one checkpoint line.</summary>
    /// <param name="checkpoint">Which beat.</param>
    /// <param name="ok">Whether it passed.</param>
    /// <param name="detail">What was seen; null becomes <c>&lt;none&gt;</c>.</param>
    public void Checkpoint(PrologueCheckpoint checkpoint, bool ok, string? detail)
    {
        _reported.Add(checkpoint);
        CheckpointsLogged++;
        LogLevel level = ok ? LogLevel.Info : LogLevel.Warning;
        Write(level,
              $"session={Session} checkpoint={Name(checkpoint)} {(ok ? "ok" : "fail")} detail={detail ?? "<none>"}");
    }

    /// <summary>
    /// Writes one round of checkpoints in the fixed order, marking the beats that never reported as failures — "step three
    /// never ran" must read the same as "step three failed", or a report cannot tell where the chain stopped.
    /// </summary>
    /// <param name="results">The beats that ran; a beat may repeat (the last result wins).</param>
    /// <returns>The lines written, in order.</returns>
    public IReadOnlyList<string> Round(IEnumerable<(PrologueCheckpoint Checkpoint, bool Ok, string? Detail)> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var byCheckpoint = new Dictionary<PrologueCheckpoint, (bool Ok, string? Detail)>();
        foreach ((PrologueCheckpoint checkpoint, bool ok, string? detail) in results)
            byCheckpoint[checkpoint] = (ok, detail);

        var lines = new List<string>(6);
        foreach (PrologueCheckpoint checkpoint in Enum.GetValues<PrologueCheckpoint>())
        {
            bool ran = byCheckpoint.TryGetValue(checkpoint, out (bool Ok, string? Detail) result);
            bool ok = ran && result.Ok;
            string detail = ran ? result.Detail ?? "<none>" : "not reported";
            lines.Add($"session={Session} checkpoint={Name(checkpoint)} {(ok ? "ok" : "fail")} detail={detail}");
            Write(ok ? LogLevel.Info : LogLevel.Warning, lines[^1]);
            _reported.Add(checkpoint);
            CheckpointsLogged++;
        }

        return lines;
    }

    /// <summary>The checkpoint's stable token, as it appears in the log.</summary>
    /// <param name="checkpoint">Which beat.</param>
    public static string Name(PrologueCheckpoint checkpoint) => checkpoint switch
    {
        PrologueCheckpoint.ScriptLoad => "script-load",
        PrologueCheckpoint.TextDecode => "text-decode",
        PrologueCheckpoint.TextureLoad => "texture-load",
        PrologueCheckpoint.FontResolve => "font-resolve",
        PrologueCheckpoint.Draw => "draw",
        _ => "audio-start",
    };

    private void Write(LogLevel level, string line) => _log?.Invoke(level, line);
}
