using System;
using Godot;
using Ome.Engine.Devices;
using Ome.Engine.Frontend;
using Ome.Ios.Diagnostics;

/// <summary>
/// The diagnostics front end sees the whole <see cref="Main"/> because it is a partial of the same class: the frame it
/// is showing (<c>_lastFrame</c>), the catalog that names a draw's texture, and the viewport readback are all private
/// to the shell. Keeping this in <c>overlay/godot/</c> as another part of the class adds no field to the upstream
/// files and needs no patch (see the team's RENDER-DUMP.md §1).
/// </summary>
public partial class Main
{
    private DiagnosticsTriggers? _diagnostics;
    private bool _prologueOpsWired;

    /// <summary>
    /// Composes the prologue's graphics observation with the natives' existing op trace. <c>Graphics.OpTrace</c> is a
    /// public settable action (<c>engine/Ome.Engine/Natives/Graphics.Surfaces.cs:47</c>), so this needs no patch: the
    /// host's trace (<see cref="Ome.Platform.Ios.Host.IosHost.PrologueOps"/>) records the picture behind
    /// <c>set-texture</c>, the <c>id=43 → SO020A.AGF</c> cross-check, <c>texture-load</c> and <c>draw</c>; the front
    /// end's own observer sees the same lines to fill the round.
    /// </summary>
    /// <param name="observe">The front end's per-line observer, or null.</param>
    internal void EnableIosPrologueOps(Action<string>? observe = null)
    {
        if (_prologueOpsWired || _graphics is null)
        {
            return;
        }

        _prologueOpsWired = true;
        Action<string>? inner = _graphics.OpTrace;
        if (observe is not null)
        {
            Action<string>? previous = inner;
            inner = line =>
            {
                observe(line);
                previous?.Invoke(line);
            };
        }

        _graphics.OpTrace = Ome.Platform.Ios.Host.IosHost.PrologueOps(inner);
    }

    /// <summary>
    /// Wire the three entry points of contract §6 to this running game. The host is a provider, not a value, because
    /// the runtime registers its adapter separately (see <see cref="IosDiagnosticsBootstrap"/>): wiring in
    /// <c>Main._Ready</c> and registering the host do not have to happen in one order.
    /// </summary>
    public DiagnosticsTriggers EnableIosDiagnostics(Func<IDiagnosticsHost?> host)
    {
        ArgumentNullException.ThrowIfNull(host);
        IosFrameCapture.Instance = this;
        DiagnosticsTriggers triggers = new DiagnosticsTriggers(host, message => GD.Print(message));
        _diagnostics = triggers;
        // The events that ask for a frame (manual key, unhandled exception, top-level scene changes) need a node of
        // their own: _Process/_Input are already implemented upstream and a partial cannot override them again.
        IosDiagnosticsRuntime.Attach(this, triggers);
        GD.Print($"[diag] capture enabled: manual (F10) / assert / scene-change sampling");
        return triggers;
    }

    /// <summary>The newest executed step (script, offset, depth), for scene-change detection and the scene field.</summary>
    internal GodotTraceStepSnapshot? DiagnosticsLatestStep() => _trace?.LatestStep;

    /// <summary>
    /// Attaches the text milestone (#W224): the first sentence the text native actually draws goes to the engine's own
    /// log (<c>[text] first-text chars=… sentence="…"</c>), which is the fact the prologue test judges. The engine exposes
    /// <see cref="Ome.Engine.Natives.TextManager.Listen"/>, so this needs no upstream change and no new field of its own.
    /// </summary>
    internal void EnableIosTextMilestone()
    {
        if (_textMilestoneWired || _text is null)
        {
            return;
        }

        _textMilestoneWired = true;
        _text.Listen(new IosTextMilestone());
    }

    private bool _textMilestoneWired;

    /// <summary>Reports the first drawn sentence once; a repeat would flood the log the prologue test reads.</summary>
    private sealed class IosTextMilestone : Ome.Engine.Natives.ITextListener
    {
        private bool _reported;

        public void StringDrawn(int surfaceSlot, int x, int y, string text, Ome.Engine.Model.AdvTextStyle style,
                                Ome.Engine.Localization.PresentedText? presented) => Report(text);

        public void VerticalStringDrawn(int surfaceSlot, int x, int y, string text, Ome.Engine.Model.AdvTextStyle style,
                                        Ome.Engine.Localization.PresentedText? presented) => Report(text);

        public void TextLayoutCreated(int layoutSlot, string text, Ome.Engine.Localization.PresentedText? presented)
            => Report(text);

        private void Report(string? text)
        {
            if (_reported || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            _reported = true;
            Ome.Platform.Ios.Host.IosHost.RecordFirstText(text.Length, text);
        }
    }

    /// <summary>The triggers, for whoever drives them (the runtime, a debug key, an assert hook).</summary>
    public DiagnosticsTriggers? IosDiagnostics => _diagnostics;

    /// <summary>The frame the screen is showing; the draw trace is read from it. Null before the first frame.</summary>
    internal FrameDescription? DiagnosticsLastFrame => _lastFrame;

    /// <summary>
    /// The on-screen pixels, read back from the viewport. <paramref name="forceDraw"/> makes the renderer draw the
    /// tree as it stands right now, which is what a layer isolation needs: the layer's visibility changed this frame,
    /// and without a draw the readback would still hold the previous composition.
    /// </summary>
    internal Image? DiagnosticsCaptureViewport(bool forceDraw = false)
    {
        if (forceDraw) RenderingServer.ForceDraw();
        Image? image = GetViewport()?.GetTexture()?.GetImage();
        if (image == null || image.IsEmpty()) return null;
        return image;
    }

    /// <summary>
    /// A draw's readable texture name: the catalog entry's name (contract §5 forbids internal ids and pointers). A
    /// script-drawn surface or a movie has no catalog entry, so it is named by its kind and engine key instead of a
    /// wrong picture name.
    /// </summary>
    internal string DiagnosticsTextureName(FrameItem item)
    {
        if (item.Kind == FrameItemKind.Fill) return "<fill>";
        if (item.Dynamic) return $"dynamic:{item.DynamicKey}";
        if (item.AssetId != 0 && _catalog?.ResolvePacked(item.AssetId) is { } entry)
            return string.IsNullOrEmpty(entry.Archive) ? entry.Name : $"{entry.Archive}/{entry.Name}";
        return item.AssetId != 0 ? $"packed:0x{item.AssetId:x8}" : "<none>";
    }

    /// <summary>Contract §4 <c>scene</c>, from what the shell actually knows: the page locator's current display and
    /// the script the trace last stepped in. Fields the shell cannot fill stay empty rather than invented.</summary>
    internal DiagnosticsScene DiagnosticsScene()
    {
        string id = _locator?.CurrentDisplay ?? "";
        string script = _trace?.LatestStep?.Script ?? "";
        return new DiagnosticsScene(id, "", "", script);
    }

    /// <summary>Contract §4 <c>viewport</c>: the readback's pixel size, and the device scale implied by it (the ratio
    /// of the drawn pixels to the viewport's own size, which needs no platform call).</summary>
    internal (int Width, int Height, int Scale) DiagnosticsViewport()
    {
        Image? image = GetViewport()?.GetTexture()?.GetImage();
        Vector2 visible = GetViewport()?.GetVisibleRect().Size ?? Vector2.Zero;
        int width = image is { } pixels ? pixels.GetWidth() : (int)visible.X;
        int height = image is { } heightPixels ? heightPixels.GetHeight() : (int)visible.Y;
        int scale = visible.X > 0 ? (int)Math.Round(width / visible.X) : 1;
        return (width, height, Math.Max(1, scale));
    }
}
