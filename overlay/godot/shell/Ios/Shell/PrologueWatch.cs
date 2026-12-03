#if OME_IOS_PLATFORM
using System;
using System.IO;
using Godot;
using Ome.Platform.Ios;
using Ome.Platform.Ios.Diagnostics;
using Ome.Platform.Ios.Host;

namespace IosShell;

/// <summary>
/// The shell's half of the prologue's six checkpoints: it measures the beats the data can prove (text decode, font
/// coverage), notices when the VM first steps inside the prologue script, and writes the fixed-order round once the
/// prologue's first frame has been drawn.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the shell observes instead of composing the VM's sink.</b> The engine builds its virtual machine inside
/// <c>Main._Ready</c> and hands it a private <c>GodotTraceSink</c> (<c>godot/Main.cs:751-802</c>); the VM keeps that sink
/// in a readonly field (<c>Ome.Engine.Vm/VirtualMachine.cs:43,259</c>) and exposes no setter, so a shell cannot wrap it
/// without patching upstream or reaching into a private field. What the shell <i>can</i> read is the sink's public state:
/// <c>LatestStep</c> (the script the VM is in) and the graphics native's public <c>OpTrace</c>. Those carry the same
/// facts — which script the prologue entered, which picture loaded, that a frame was drawn — so the beats are measured
/// from them rather than claimed.
/// </para>
/// <para>
/// <b>What it never does.</b> It does not report a beat it cannot see: <c>audio-start</c> has no observation point here,
/// so it stays unreported and the round prints it as <c>fail detail=not reported</c>. A data probe that could not read
/// the script reports <c>fail</c> with the reason, never a green line.
/// </para>
/// </remarks>
public partial class PrologueWatch : Node
{
    /// <summary>How long after the prologue's first step the round is written even if no frame was drawn.</summary>
    public const double RoundTimeoutSeconds = 10.0;

    /// <summary>The texture op the graphics native prints when a picture is bound.</summary>
    private const string SetTexturePrefix = "set-texture";

    /// <summary>The texture op the graphics native prints when a picture is drawn.</summary>
    private const string DrawTexturePrefix = "draw-texture";

    private readonly Main _main;
    private readonly string _gameRoot;
    private readonly PrologueBeats _beats = new();

    private Font? _font;
    private bool _prologueSeen;
    private bool _roundWritten;
    private double _sincePrologue;

    /// <summary>Builds the watcher for one engine node and the game root it was started on.</summary>
    /// <param name="main">The engine node the shell just added.</param>
    /// <param name="gameRoot">The directory the import check accepted.</param>
    public PrologueWatch(Main main, string gameRoot)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _gameRoot = gameRoot ?? throw new ArgumentNullException(nameof(gameRoot));
        Name = "PrologueWatch";
    }

    /// <summary>How many beats the front end has recorded so far (for a report or a test).</summary>
    public PrologueBeats Beats => _beats;

    public override void _Ready()
    {
        // The two data-side beats need no engine: read the prologue script through the same loose-first provider the
        // rest of the port uses, and ask the device font about every character it contains.
        _font = ShellFonts.Create();
        ProbeData();

        // The picture and draw beats ride the graphics native's public op trace; composing here also keeps the
        // runtime's own prologue trace (PrologueOps) fed, because it wraps whatever inner action this leaves.
        _main.EnableIosPrologueOps(ObserveOp);
        // The first sentence the text native draws goes to the engine's own log (#W224): that line is what tells a
        // device report whether the prologue reached the screen, so it must come from the real draw, not from a decode.
        _main.EnableIosTextMilestone();
    }

    public override void _Process(double delta)
    {
        if (_roundWritten)
        {
            return;
        }

        if (!_prologueSeen)
        {
            var step = _main.DiagnosticsLatestStep();
            string? script = step?.Script;
            if (script is { Length: > 0 } && IsPrologueScript(script))
            {
                _prologueSeen = true;
                // The engine's own log gets the two facts a device report needs before the text can be judged (#W224):
                // the script ("[vm] script=SC0000.BIN loaded bytes=…") and the first instruction of it
                // ("[vm] exec opcode=0x… at=0x…"). Both come from the trace's newest step — the real executed one.
                if (step is { } first)
                {
                    IosHost.RecordScriptLoaded(first.Script, ScriptBytes(first.Script));
                    IosHost.RecordOpcode(first.Opcode, first.Offset);
                }

                // "Before the prologue runs" is exactly here: the first step inside the prologue script. The host's own
                // BeginPrologue writes the script-load line and arms the jump trace; the shell's own report below names
                // the script it actually saw.
                IosHost.BeginPrologue();
                Report(PrologueCheckpoint.ScriptLoad, true, $"{script} (first step seen)");
                // The jump's target is a fact now; its call-script id is not observable from here, so the line omits it
                // rather than inventing one.
                IosHost.Prologue?.Jump(script);
            }
            return;
        }

        _sincePrologue += delta;
        if (_beats.Reported(PrologueCheckpoint.Draw) || _sincePrologue >= RoundTimeoutSeconds)
        {
            WriteRound();
        }
    }

    /// <summary>Whether a script name is the prologue's first script (case-insensitive, extension optional).</summary>
    /// <param name="script">The script name the trace reports.</param>
    /// <returns><c>true</c> for <c>SC0000.BIN</c> and its extension-less form.</returns>
    public static bool IsPrologueScript(string? script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return false;
        }

        string name = Path.GetFileName(script.Trim());
        return name.Equals(PrologueTextProbe.PrologueScript, StringComparison.OrdinalIgnoreCase)
               || name.Equals(Path.GetFileNameWithoutExtension(PrologueTextProbe.PrologueScript), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The script's size, read from the game root's loose layer (the layer the prologue's first script is in). A script
    /// only present in an archive reports <c>0</c>: the line still names it, and the engine's own read count follows.
    /// </summary>
    /// <param name="script">The script name the trace reported.</param>
    /// <returns>The loose file's size in bytes, or 0.</returns>
    private int ScriptBytes(string script)
    {
        try
        {
            string path = Path.Combine(_gameRoot, Path.GetFileName(script));
            return File.Exists(path) ? (int)new FileInfo(path).Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private void ProbeData()
    {
        try
        {
            ResourceProvider provider = ResourceProvider.Open(_gameRoot);
            PrologueTextReport report = PrologueTextProbe.Probe(
                provider, PrologueTextProbe.PrologueScript, _font is null ? null : ch => _font.HasChar(ch));
            (bool textOk, string textDetail) = PrologueTextProbe.TextDecode(report);
            Report(PrologueCheckpoint.TextDecode, textOk, textDetail);
            (bool fontOk, string fontDetail) = PrologueTextProbe.FontResolve(report);
            Report(PrologueCheckpoint.FontResolve, fontOk, fontDetail);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Report(PrologueCheckpoint.TextDecode, false, $"probe failed: {error.GetType().Name}: {error.Message}");
            Report(PrologueCheckpoint.FontResolve, false, $"probe failed: {error.GetType().Name}");
        }
    }

    /// <summary>Records one front-end beat and writes its line immediately (the round repeats it in fixed order).</summary>
    private void Report(PrologueCheckpoint checkpoint, bool ok, string detail)
    {
        _beats.Report(checkpoint, ok, detail);
        IosHost.ReportPrologueCheckpoint(checkpoint, ok, detail);
    }

    /// <summary>Feeds one graphics op line: the picture behind a bind, and the fact that a frame was drawn.</summary>
    private void ObserveOp(string line)
    {
        if (line.StartsWith(DrawTexturePrefix, StringComparison.Ordinal))
        {
            _beats.Report(PrologueCheckpoint.Draw, true, "frame drawn (draw-texture)");
            return;
        }

        if (line.StartsWith(SetTexturePrefix, StringComparison.Ordinal))
        {
            bool refused = line.Contains("refused", StringComparison.Ordinal);
            string detail = line.Length <= 160 ? line : line[..160];
            _beats.Report(PrologueCheckpoint.TextureLoad, !refused, detail);
        }
    }

    private void WriteRound()
    {
        _roundWritten = true;
        _beats.WriteRound(IosHost.Prologue);
        SetProcess(false);
        GD.Print($"[prologue] round written: {_beats.Count}/6 beats reported from the shell");
    }
}
#endif
