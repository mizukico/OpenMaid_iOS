using System.Globalization;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>Why a frame was captured (`DIAGNOSTICS-SCHEMA.md` §4 <c>trigger</c>).</summary>
public enum CaptureTrigger
{
    /// <summary>The user asked for it.</summary>
    Manual,

    /// <summary>An assertion or a caught exception asked for evidence.</summary>
    Assert,

    /// <summary>The scene-change sampler picked this transition (`§6`, one in fifty by default).</summary>
    SceneChange,
}

/// <summary>A capture the frontend is expected to perform.</summary>
/// <param name="Seq">The frame's number, which is also its folder name (<c>0001</c>).</param>
/// <param name="Trigger">Why it was requested.</param>
/// <param name="Reason">A short text for a manifest reader, when there is one.</param>
public sealed record CaptureRequest(int Seq, CaptureTrigger Trigger, string? Reason)
{
    /// <summary>The folder name of this frame, four digits.</summary>
    public string FolderName => Seq.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>The folder, relative to <c>Diagnostics</c>.</summary>
    public string RelativeDirectory => Path.Combine("frames", FolderName);
}

/// <summary>
/// What the frontend wrote for one frame, and everything the runtime needs to write <c>manifest.json</c> and validate
/// the folder without knowing anything about Godot's nodes.
/// </summary>
public sealed record FrameCaptureInfo
{
    /// <summary>Why this frame was captured.</summary>
    public required CaptureTrigger Trigger { get; init; }

    /// <summary>The frame's number, which names its folder.</summary>
    public required int Seq { get; init; }

    /// <summary>The scene that was on screen, quoted into the manifest.</summary>
    public required SceneSnapshot Scene { get; init; }

    /// <summary>The engine's own drawing order, front to back.</summary>
    public required IReadOnlyList<string> LayerOrder { get; init; }

    /// <summary>The layers whose isolated images the frontend wrote (each is <c>pass-&lt;name&gt;.png</c>).</summary>
    public IReadOnlyList<string> LayersWritten { get; init; } = [];

    /// <summary>The layers the engine does not have in this scene; the manifest lists them, and no empty image is
    /// invented for them.</summary>
    public IReadOnlyList<string> LayersMissing { get; init; } = [];

    /// <summary>The viewport the frame was drawn into.</summary>
    public int ViewportWidth { get; init; }

    /// <summary>The viewport's height.</summary>
    public int ViewportHeight { get; init; }

    /// <summary>The device scale the game drew at.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>How many drawing calls <c>drawtrace.jsonl</c> holds.</summary>
    public int DrawCallCount { get; init; }

    /// <summary>Whether the trace hit the per-frame line cap and was cut short.</summary>
    public bool DrawTraceTruncated { get; init; }

    /// <summary>A short reason for an <see cref="CaptureTrigger.Assert"/> capture.</summary>
    public string? Reason { get; init; }

    /// <summary>When it was taken; defaults to now.</summary>
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Throws when the record could not describe a real frame.</summary>
    public FrameCaptureInfo Validate()
    {
        if (Seq < 1) throw new ArgumentOutOfRangeException(nameof(Seq), Seq, "frames are numbered from 1");
        ArgumentNullException.ThrowIfNull(Scene);
        Scene.Validate();
        ArgumentNullException.ThrowIfNull(LayerOrder);
        if (LayerOrder.Count == 0) throw new ArgumentException("a frame reports the engine's layer order", nameof(LayerOrder));
        if (ViewportWidth <= 0 || ViewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(ViewportWidth), "a frame has a viewport");
        foreach (string layer in LayersWritten)
            if (!LayerOrder.Contains(layer, StringComparer.Ordinal))
                throw new ArgumentException($"layer '{layer}' is not in the engine's layer order", nameof(LayersWritten));
        foreach (string layer in LayersMissing)
            if (!LayerOrder.Contains(layer, StringComparer.Ordinal))
                throw new ArgumentException($"layer '{layer}' is not in the engine's layer order", nameof(LayersMissing));
        return this;
    }
}
