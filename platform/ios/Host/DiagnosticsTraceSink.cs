#if OME_IOS_PLATFORM
using System;
using System.IO;
using Ome.Engine.Diagnostics;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// Feeds the engine's frame trace into <c>scene.txt</c>, so a user's "chapter 3 battle" maps to the script that was
/// actually loaded.
/// </summary>
/// <remarks>
/// <para>
/// The engine needs no change for this: <see cref="ITraceSink"/> is already injected into the VM
/// (<c>VirtualMachine(sink: …)</c>), and <see cref="TraceEvent.FrameEnter"/> carries <c>Script.Name</c>, which the Sys4
/// provider sets from the catalog entry's name — the <c>$N$</c>-prefixed name actually loaded (<c>$3$SC3050.BIN</c>),
/// which is exactly what the contract's <c>script</c> field requires.
/// </para>
/// <para>
/// Only the top-level frame is a scene: nested calls (depth 2 and up) are function calls inside the same scene, and
/// recording them would bury the useful last line. <see cref="TracingSteps"/> stays false so the VM keeps its hot
/// path free — this sink costs one branch per frame entry and a file write only when the scene changes.
/// </para>
/// </remarks>
public sealed class DiagnosticsTraceSink : ITraceSink
{
    private readonly DiagnosticsSession _session;
    private readonly Func<string?>? _mode;
    private readonly Func<string?>? _chapter;

    /// <param name="session">The package to record scenes into.</param>
    /// <param name="mode">The mode the frontend knows (<c>adv</c>, <c>battle</c>, <c>menu</c>); null records
    /// <c>unknown</c> rather than a guess.</param>
    /// <param name="chapter">The chapter, when the frontend can tell.</param>
    public DiagnosticsTraceSink(DiagnosticsSession session, Func<string?>? mode = null,
                                Func<string?>? chapter = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _mode = mode;
        _chapter = chapter;
    }

    /// <summary>The VM skips per-instruction events while this is false.</summary>
    public bool TracingSteps => false;

    /// <summary>Records a top-level frame entry as a scene change; everything else is ignored.</summary>
    public void Emit(in TraceEvent e)
    {
        if (e.Kind != TraceEventKind.FrameEnter || e.Depth != 1) return;
        if (e.Name is not { Length: > 0 } script) return;
        try
        {
            string mode = _mode?.Invoke() is { Length: > 0 } knownMode ? knownMode : "unknown";
            _session.RecordScene(SceneSnapshot.FromScript(script, mode, _chapter?.Invoke()));
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            // The trace sink is observe-only: a diagnostics failure must not disturb the VM.
            _session.Log.WriteException(LogLevel.Warning, "scene", error, "the scene entry was not recorded");
        }
    }

    /// <summary>
    /// Composes this sink with the host's own (a timeline or perf sink) so both see every event.
    /// </summary>
    public static ITraceSink Compose(ITraceSink? inner, DiagnosticsTraceSink diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        return inner is null ? diagnostics : new Composite(inner, diagnostics);
    }

    private sealed class Composite(ITraceSink inner, DiagnosticsTraceSink diagnostics) : ITraceSink
    {
        // Steps are on if either sink wants them; the VM gates the hot path on this single answer.
        public bool TracingSteps => inner.TracingSteps || diagnostics.TracingSteps;

        public void Emit(in TraceEvent e)
        {
            inner.Emit(in e);
            diagnostics.Emit(in e);
        }
    }
}
#endif
