#if OME_IOS_PLATFORM
using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Ome.Engine.Diagnostics;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// Connects the engine's two existing observation seams to <see cref="PrologueTrace"/>: the VM's <see cref="ITraceSink"/>
/// (which carries the resolved call-script name — the TITLE→prologue jump) and the graphics natives' op trace (which writes
/// <c>set-texture … res=0x… -&gt; NAME</c> — the picture behind global 12613).
/// </summary>
/// <remarks>
/// <para>
/// Nothing is patched into the engine: both seams are public and the shell already composes sinks, so the prologue lines ride
/// along with the diagnostics the engine emits anyway. The host arms the trace just before the prologue so unrelated
/// call-scripts do not fill the log, and it emits one round only (startup + the prologue's first frame).
/// </para>
/// <para>
/// <b>Who calls this.</b> The shell composes <see cref="ComposeSink"/> with whatever sink it already passes to the VM, and
/// <see cref="ComposeOps"/> with the <c>OpTrace</c> it already assigns on the graphics native. The prologue's start calls
/// <see cref="Begin"/>.
/// </para>
/// </remarks>
public static class PrologueTraceHost
{
    /// <summary>Engine op line: <c>set-texture slot=3 res=0x2b -&gt; SO020A.AGF</c> (the load succeeded).</summary>
    private static readonly Regex SetTexture = new(
        @"^set-texture slot=(?<slot>\d+) res=0x(?<res>[0-9a-fA-F]+)(?: -> (?<name>\S+))?(?: (?<rest>.*))?$",
        RegexOptions.CultureInvariant);

    /// <summary>Engine op line: <c>draw-texture slot=…</c>.</summary>
    private static readonly Regex DrawTexture = new(@"^draw-texture slot=\d+", RegexOptions.CultureInvariant);

    private static PrologueTrace? _trace;
    private static bool _armed;
    private static bool _jumpLogged;

    /// <summary>The trace this host feeds; null until the platform layer starts.</summary>
    public static PrologueTrace? Trace => _trace;

    /// <summary>Installs the trace (called once by <see cref="IosHost.Start"/>).</summary>
    /// <param name="trace">The trace writing channel <c>prologue</c>.</param>
    public static void Attach(PrologueTrace trace)
    {
        _trace = trace ?? throw new ArgumentNullException(nameof(trace));
        _armed = false;
        _jumpLogged = false;
    }

    /// <summary>Arms the jump line: the next call-script the VM dispatches is the one TITLE takes into the prologue.</summary>
    /// <param name="trace">The trace to write to; null does nothing.</param>
    public static void Begin(PrologueTrace? trace)
    {
        if (trace is null) return;
        _trace = trace;
        _armed = true;
        _jumpLogged = false;
    }

    /// <summary>Wraps the VM sink so call-script dispatches and frame entries feed the trace, without changing the inner one.</summary>
    /// <param name="trace">The trace to feed.</param>
    /// <param name="inner">The sink the shell already uses, or null.</param>
    public static ITraceSink? ComposeSink(PrologueTrace? trace, ITraceSink? inner = null)
        => trace is null ? inner : new PrologueSink(trace, inner);

    /// <summary>Wraps the graphics op trace so <c>set-texture</c>'s picture is recorded and cross-checked.</summary>
    /// <param name="trace">The trace to feed.</param>
    /// <param name="inner">The op trace the shell already uses, or null.</param>
    public static Action<string>? ComposeOps(PrologueTrace? trace, Action<string>? inner = null) => trace is null
        ? inner
        : line =>
        {
            inner?.Invoke(line);
            ObserveOp(trace, line);
        };

    /// <summary>Feeds one graphics op line; exposed for a test and for a shell that already owns the loop.</summary>
    /// <param name="trace">The trace to feed.</param>
    /// <param name="line">One line from the graphics natives' <c>OpTrace</c>.</param>
    public static void ObserveOp(PrologueTrace trace, string line)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentNullException.ThrowIfNull(line);

        if (SetTexture.Match(line) is { Success: true } match)
        {
            if (!int.TryParse(match.Groups["res"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                              out int resourceId))
            {
                return;
            }

            string? name = match.Groups["name"].Success ? match.Groups["name"].Value : null;
            trace.TextureGlobal(resourceId, name);
            bool refused = line.Contains("refused", StringComparison.Ordinal);
            trace.Checkpoint(PrologueCheckpoint.TextureLoad, !refused, name ?? line);
            trace.VerifySetTexture(0, resourceId, name);
            return;
        }

        if (DrawTexture.IsMatch(line))
            trace.Checkpoint(PrologueCheckpoint.Draw, true, "frame drawn");
    }

    /// <summary>The VM sink: a call-script dispatch is the TITLE→prologue jump while armed; a frame entry is the script load.</summary>
    private sealed class PrologueSink(PrologueTrace trace, ITraceSink? inner) : ITraceSink
    {
        public bool TracingSteps => inner?.TracingSteps ?? false;

        public void Emit(in TraceEvent e)
        {
            inner?.Emit(e);
            switch (e.Kind)
            {
                case TraceEventKind.CallScript when _armed && !_jumpLogged:
                    _jumpLogged = true;
                    _armed = false;
                    // A call-script dispatch is what this seam sees; that it read global 1481 is the audit's static
                    // finding, not something this event proves (W135), so the attribution says so and the target stands
                    // on its own.
                    trace.Jump(e.Name, e.Id, from: "call-script");
                    break;
                case TraceEventKind.FrameEnter when e.Cause == FrameCause.CallScript:
                    if (e.Name is { Length: > 0 } script)
                        trace.Checkpoint(PrologueCheckpoint.ScriptLoad, true, script);
                    break;
            }
        }
    }
}
#endif
