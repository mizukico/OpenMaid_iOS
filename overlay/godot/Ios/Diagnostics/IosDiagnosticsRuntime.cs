using System;
using Godot;
using Ome.Engine.Frontend;
using Ome.Ios.Diagnostics;

namespace Ome.Ios.Diagnostics;

/// <summary>
/// Drives the three diagnostics triggers of contract §6, because nothing else did: the runtime owns the frame
/// directory, but the events that ask for a frame are the front end's.
/// </summary>
/// <remarks>
/// <para>
/// It is a child <see cref="Node"/> rather than an override of <c>Main._Process</c>/<c>_Input</c>: those methods are
/// already implemented upstream, and a partial class cannot override one twice. A child node receives input before
/// the engine's own handler and can be removed with the scene.
/// </para>
/// <para>
/// Nothing here runs every frame except a string comparison: a capture only happens on the manual key, on an
/// unhandled exception, or on every <see cref="DiagnosticsTriggers.SceneChangeSampleEvery"/>th top-level scene change.
/// The contract forbids always-on recording.
/// </para>
/// </remarks>
public partial class IosDiagnosticsRuntime : Node
{
    /// <summary>The key that asks for a manual frame (contract §6 "用户手动").</summary>
    public static readonly Key ManualKey = Key.F10;

    private Main _main = null!;
    private DiagnosticsTriggers _triggers = null!;
    private string _lastScript = string.Empty;
    private UnhandledExceptionEventHandler? _onUnhandled;

    /// <summary>Attaches the driver to a running game (called once from <c>EnableIosDiagnostics</c>).</summary>
    /// <param name="main">The game whose frame is captured.</param>
    /// <param name="triggers">The triggers to drive.</param>
    /// <returns>The attached node.</returns>
    public static IosDiagnosticsRuntime Attach(Main main, DiagnosticsTriggers triggers)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(triggers);
        var node = new IosDiagnosticsRuntime { Name = "IosDiagnosticsRuntime", _main = main, _triggers = triggers };
        main.AddChild(node);
        return node;
    }

    /// <summary>Captures a frame as the manual trigger, for a debug button or a remote command.</summary>
    /// <returns>Whether a frame was written.</returns>
    public bool RequestManual() => _triggers.RequestManual();

    /// <summary>Captures a frame as the assert trigger, for an assertion hook.</summary>
    /// <returns>Whether a frame was written.</returns>
    public bool RequestAssert() => _triggers.RequestAssert();

    public override void _Ready()
    {
        // The debug page's two buttons reach the host through this bridge.
        Ome.Platform.Ios.Diagnostics.DiagnosticsActionsBridge.Current = new IosDiagnosticsActions();

        // An unhandled exception on this thread is the contract's "断言/异常自动" trigger. The capture may fail
        // during teardown; that is logged by the triggers and never allowed to replace the original exception.
        _onUnhandled = (_, _) =>
        {
            try
            {
                _triggers.RequestAssert();
            }
            catch (Exception)
            {
                // A capture must never mask the crash it is reporting.
            }
        };
        AppDomain.CurrentDomain.UnhandledException += _onUnhandled;
    }

    public override void _ExitTree()
    {
        if (_onUnhandled is not null)
        {
            AppDomain.CurrentDomain.UnhandledException -= _onUnhandled;
            _onUnhandled = null;
        }
    }

    /// <summary>The manual key, plus scene-change sampling.</summary>
    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Echo: false } key && key.Keycode == ManualKey)
        {
            GetViewport().SetInputAsHandled();
            _triggers.RequestManual();
        }
    }

    /// <summary>
    /// Scene-change sampling: the trace's top-level frame (depth 1) changing script is a scene change. Deeper frames
    /// are script calls inside the same scene and must not count, or a busy scene would trigger the sampler.
    /// </summary>
    public override void _Process(double delta)
    {
        GodotTraceStepSnapshot? step = _main.DiagnosticsLatestStep();
        if (step is not { } latest || latest.Depth != 1)
        {
            return;
        }
        if (string.IsNullOrEmpty(latest.Script) || string.Equals(latest.Script, _lastScript, StringComparison.Ordinal))
        {
            return;
        }
        _lastScript = latest.Script;
        _triggers.NotifySceneChanged();
    }
}
