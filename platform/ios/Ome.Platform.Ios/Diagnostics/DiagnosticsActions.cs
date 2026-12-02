namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// The layer names a diagnostics frame can name. The engine composites a frame into one picture shown as a single
/// CanvasItem; the shell's own overlays (menu bar, exit dim, dialogs) are separate <c>CanvasLayer</c>s that exist only
/// while they are open. So the one layer every frame has is <see cref="Canvas"/>; the conditional overlays are
/// captured as extra passes when they exist, never reported as "missing" on a frame that does not show them.
/// </summary>
public static class DiagnosticsLayerNames
{
    /// <summary>The always-present composite layer: the engine picture plus the shell's plain HUD Controls.</summary>
    public const string Canvas = "canvas";

    /// <summary>The layers every frame is expected to have.</summary>
    public static readonly string[] Expected = [Canvas];
}

/// <summary>Outcome of a diagnostics action the user asked for, ready to show on the screen.</summary>
/// <param name="Ok">Whether the action was accepted.</param>
/// <param name="Message">One line for the user.</param>
/// <param name="Path">The exported zip, when the action produced one.</param>
public sealed record DiagnosticsActionResult(bool Ok, string Message, string? Path = null)
{
    /// <summary>A successful action.</summary>
    public static DiagnosticsActionResult Success(string message, string? path = null) => new(true, message, path);

    /// <summary>A refused or failed action, with the reason.</summary>
    public static DiagnosticsActionResult Failure(string message) => new(false, message);
}

/// <summary>
/// The two diagnostics actions the debug page needs. Implemented by the host layer (which owns the diagnostics session
/// and the frame directory); the page only sees this interface, so the buttons can be exercised on a desktop and a
/// build without the runtime says "diagnostics not wired" instead of crashing.
/// </summary>
public interface IDiagnosticsActions
{
    /// <summary>Whether this build carries a diagnostics package at all.</summary>
    bool IsAvailable { get; }

    /// <summary>Asks for one frame; the capture itself completes after the next draw.</summary>
    /// <param name="reason">Why the capture was asked for (logged with the frame).</param>
    /// <returns>Whether the request was accepted.</returns>
    DiagnosticsActionResult RequestCapture(string reason);

    /// <summary>Packs the diagnostics directory into the zip a user can share.</summary>
    /// <returns>The zip path on success; a failure with the reason otherwise.</returns>
    DiagnosticsActionResult Export();
}

/// <summary>Where the host registers its <see cref="IDiagnosticsActions"/>; the debug page reads it.</summary>
public static class DiagnosticsActionsBridge
{
    /// <summary>The registered actions, or <c>null</c> when this build has no diagnostics host.</summary>
    public static IDiagnosticsActions? Current { get; set; }

    /// <summary>Asks for a frame through the registered actions (or says why it cannot).</summary>
    /// <param name="reason">Why the capture was asked for.</param>
    /// <param name="actions">Overrides the registered actions (a test passes a fake).</param>
    /// <returns>The action result to show.</returns>
    public static DiagnosticsActionResult RequestCapture(string reason, IDiagnosticsActions? actions = null)
    {
        IDiagnosticsActions? target = actions ?? Current;
        return target is null
            ? DiagnosticsActionResult.Failure("诊断未接入：这个包没有运行时的诊断包（本地壳构建）。")
            : target.RequestCapture(reason);
    }

    /// <summary>Exports the diagnostics package through the registered actions (or says why it cannot).</summary>
    /// <param name="actions">Overrides the registered actions (a test passes a fake).</param>
    /// <returns>The action result to show; the zip path is on success.</returns>
    public static DiagnosticsActionResult Export(IDiagnosticsActions? actions = null)
    {
        IDiagnosticsActions? target = actions ?? Current;
        return target is null
            ? DiagnosticsActionResult.Failure("诊断未接入：这个包没有运行时的诊断包（本地壳构建）。")
            : target.Export();
    }
}
