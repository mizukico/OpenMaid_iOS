using System.Globalization;
using System.Text.Json;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>One frame as the package can prove it: what it claims, and which of its files are actually there.</summary>
/// <param name="Seq">The frame's number.</param>
/// <param name="RelativeDirectory">Its folder under <c>Diagnostics</c>.</param>
/// <param name="Complete">Every file its manifest names is present.</param>
/// <param name="Missing">The files the manifest names but the folder lacks.</param>
/// <param name="Files">The files that are present.</param>
/// <param name="CapturedAtUtc">From the manifest, when it could be read.</param>
/// <param name="Trigger">From the manifest, when it could be read.</param>
/// <param name="SceneId">The scene the manifest names, when it could be read.</param>
public sealed record FrameValidation(
    int Seq,
    string RelativeDirectory,
    bool Complete,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Files,
    string? CapturedAtUtc,
    string? Trigger,
    string? SceneId);

/// <summary>
/// The frame side of the package: writing <c>manifest.json</c>, checking a frame's files, keeping the newest
/// <see cref="DiagnosticsOptions.MaxFrames"/> of them, and summarising all of it in <c>index.json</c>.
/// </summary>
/// <remarks>
/// The runtime never draws: the frontend writes <c>shot.png</c>, the <c>pass-*.png</c> images and
/// <c>drawtrace.jsonl</c>. What the runtime owns is the promise that a frame in the package is either complete or
/// says exactly what it is missing — a half-written frame must not read as a whole one, which is what a user's
/// report would then be built on.
/// </remarks>
public static class FrameIndex
{
    /// <summary>The folder the contract names.</summary>
    public const string FramesFolder = "frames";

    /// <summary>The summary file the contract names.</summary>
    public const string IndexFileName = "index.json";

    /// <summary>The final composited frame (<c>§1</c>).</summary>
    public const string ShotFileName = "shot.png";

    /// <summary>The ordered drawing calls of one frame.</summary>
    public const string DrawTraceFileName = "drawtrace.jsonl";

    /// <summary>Writes <c>frames/NNNN/manifest.json</c> for a frame the frontend has finished writing.</summary>
    public static string WriteManifest(string diagnosticsDirectory, FrameCaptureInfo capture, BuildStamp stamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticsDirectory);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(stamp);
        capture.Validate();

        string relative = Path.Combine(FramesFolder, capture.Seq.ToString("0000", CultureInfo.InvariantCulture));
        string directory = Path.Combine(diagnosticsDirectory, relative);
        System.IO.Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "manifest.json");

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteNumber("seq", capture.Seq);
            json.WriteString("captured_at_utc",
                             capture.CapturedAtUtc.ToUniversalTime()
                                 .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            json.WriteString("trigger", TriggerName(capture.Trigger));
            json.WriteString("build", stamp.StampValue);
            if (capture.Reason is { Length: > 0 } reason) json.WriteString("reason", reason);
            json.WriteStartObject("scene");
            json.WriteString("id", capture.Scene.Id);
            json.WriteString("mode", capture.Scene.Mode);
            if (capture.Scene.Chapter is { Length: > 0 } chapter) json.WriteString("chapter", chapter);
            json.WriteString("script", capture.Scene.Script);
            json.WriteEndObject();
            json.WriteStartArray("layer_order");
            foreach (string layer in capture.LayerOrder) json.WriteStringValue(layer);
            json.WriteEndArray();
            json.WriteStartArray("layers");
            foreach (string layer in capture.LayersWritten)
            {
                json.WriteStartObject();
                json.WriteString("name", layer);
                json.WriteString("file", $"pass-{layer}.png");
                json.WriteBoolean("visible", true);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("layers_missing");
            foreach (string layer in capture.LayersMissing) json.WriteStringValue(layer);
            json.WriteEndArray();
            json.WriteString("shot", ShotFileName);
            json.WriteStartObject("viewport");
            json.WriteNumber("w", capture.ViewportWidth);
            json.WriteNumber("h", capture.ViewportHeight);
            json.WriteNumber("scale", capture.Scale);
            json.WriteEndObject();
            json.WriteStartObject("draw_calls");
            json.WriteString("file", DrawTraceFileName);
            json.WriteNumber("count", capture.DrawCallCount);
            if (capture.DrawTraceTruncated) json.WriteBoolean("truncated", true);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        AtomicFileWriter.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    /// <summary>Every frame folder, oldest first, with the files it names and the ones it lacks.</summary>
    public static IReadOnlyList<FrameValidation> Scan(string diagnosticsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticsDirectory);
        string framesRoot = Path.Combine(diagnosticsDirectory, FramesFolder);
        if (!System.IO.Directory.Exists(framesRoot)) return [];

        var frames = new List<FrameValidation>();
        foreach (string folder in System.IO.Directory.EnumerateDirectories(framesRoot)
                     .Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(folder);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int seq)) continue;
            frames.Add(Validate(framesRoot, folder, name, seq));
        }
        frames.Sort((left, right) => left.Seq.CompareTo(right.Seq));
        return frames;
    }

    /// <summary>
    /// Deletes the oldest frames so that at most <paramref name="maxFrames"/> remain, and returns the numbers deleted.
    /// A frame is the largest thing in the package, so this is what keeps a long session bounded.
    /// </summary>
    public static IReadOnlyList<int> Prune(string diagnosticsDirectory, int maxFrames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFrames, 1);
        IReadOnlyList<FrameValidation> frames = Scan(diagnosticsDirectory);
        var deleted = new List<int>();
        int excess = frames.Count - maxFrames;
        foreach (FrameValidation frame in frames)
        {
            if (excess <= 0) break;
            string folder = Path.Combine(diagnosticsDirectory, frame.RelativeDirectory);
            try
            {
                System.IO.Directory.Delete(folder, recursive: true);
                deleted.Add(frame.Seq);
                excess--;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A frame that cannot be removed stays; the next capture tries again.
            }
        }
        return deleted;
    }

    /// <summary>
    /// Writes <c>index.json</c>: every frame with its completeness, plus the build and data identity a reader needs to
    /// know whether the report is even about this build.
    /// </summary>
    /// <param name="diagnosticsDirectory">The <c>Diagnostics</c> folder.</param>
    /// <param name="stamp">The build and data identity.</param>
    /// <param name="saves">Save metadata when the session collected it; hashes and sizes only.</param>
    /// <param name="bundle">The export summary, when the package was produced by an export.</param>
    public static string WriteIndex(string diagnosticsDirectory, BuildStamp stamp,
                                    IReadOnlyList<SaveFingerprint>? saves = null,
                                    BundleSummary? bundle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticsDirectory);
        ArgumentNullException.ThrowIfNull(stamp);
        IReadOnlyList<FrameValidation> frames = Scan(diagnosticsDirectory);
        byte[] json = BuildIndexJson(frames, stamp, saves, bundle, DateTimeOffset.UtcNow);
        string path = Path.Combine(diagnosticsDirectory, IndexFileName);
        AtomicFileWriter.WriteAllBytes(path, json);
        return path;
    }

    /// <summary>The index document for <paramref name="frames"/>, without touching the disk (used by the export).</summary>
    public static byte[] BuildIndexJson(IReadOnlyList<FrameValidation> frames, BuildStamp stamp,
                                        IReadOnlyList<SaveFingerprint>? saves, BundleSummary? bundle,
                                        DateTimeOffset generatedAtUtc)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteString("schema", "v1");
            json.WriteString("generated_at_utc", generatedAtUtc.ToUniversalTime()
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            json.WriteString("build", stamp.StampValue);
            json.WriteString("data", stamp.DataVersion);
            json.WriteStartArray("frames");
            foreach (FrameValidation frame in frames)
            {
                json.WriteStartObject();
                json.WriteNumber("seq", frame.Seq);
                json.WriteString("dir", frame.RelativeDirectory.Replace('\\', '/'));
                if (frame.CapturedAtUtc is { } capturedAt) json.WriteString("captured_at_utc", capturedAt);
                if (frame.Trigger is { } trigger) json.WriteString("trigger", trigger);
                if (frame.SceneId is { } scene) json.WriteString("scene", scene);
                json.WriteBoolean("complete", frame.Complete);
                json.WriteStartArray("missing");
                foreach (string missing in frame.Missing) json.WriteStringValue(missing);
                json.WriteEndArray();
                json.WriteStartArray("files");
                foreach (string file in frame.Files) json.WriteStringValue(file);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartObject("totals");
            json.WriteNumber("frames", frames.Count);
            json.WriteNumber("complete", frames.Count(frame => frame.Complete));
            json.WriteNumber("incomplete", frames.Count(frame => !frame.Complete));
            json.WriteEndObject();
            if (saves is not null)
            {
                // Additive field: the contract's §6 says saves are reported as hashes only, without naming a file for
                // them. The internal DIAGNOSTICS doc proposes it as index.json's "saves" (awaiting the schema owner).
                json.WriteStartArray("saves");
                foreach (SaveFingerprint save in saves)
                {
                    json.WriteStartObject();
                    json.WriteString("name", save.Name);
                    json.WriteNumber("bytes", save.Bytes);
                    json.WriteString("sha256", save.Sha256);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            if (bundle is not null)
            {
                json.WriteStartObject("bundle");
                json.WriteString("created_at_utc", bundle.CreatedAtUtc.ToUniversalTime()
                    .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                json.WriteNumber("bytes", bundle.Bytes);
                json.WriteStartArray("dropped_frames");
                foreach (int seq in bundle.DroppedFrames) json.WriteNumberValue(seq);
                json.WriteEndArray();
                json.WriteStartArray("dropped_logs");
                foreach (string log in bundle.DroppedLogs) json.WriteStringValue(log);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>The name a trigger takes in the manifest and the index.</summary>
    public static string TriggerName(CaptureTrigger trigger) => trigger switch
    {
        CaptureTrigger.Manual => "manual",
        CaptureTrigger.Assert => "assert",
        _ => "scene_change",
    };

    private static FrameValidation Validate(string framesRoot, string folder, string name, int seq)
    {
        string relative = Path.Combine(FramesFolder, name);
        var present = new List<string>();
        var missing = new List<string>();
        string manifestPath = Path.Combine(folder, "manifest.json");

        string? capturedAt = null;
        string? trigger = null;
        string? sceneId = null;
        var named = new List<string>();

        if (!File.Exists(manifestPath))
        {
            missing.Add("manifest.json");
        }
        else
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
                JsonElement root = document.RootElement;
                if (root.TryGetProperty("captured_at_utc", out JsonElement at)) capturedAt = at.GetString();
                if (root.TryGetProperty("trigger", out JsonElement kind)) trigger = kind.GetString();
                if (root.TryGetProperty("scene", out JsonElement scene)
                    && scene.TryGetProperty("id", out JsonElement id))
                    sceneId = id.GetString();
                if (root.TryGetProperty("shot", out JsonElement shot) && shot.GetString() is { Length: > 0 } shotName)
                    named.Add(shotName);
                else
                    missing.Add(ShotFileName);
                if (root.TryGetProperty("layers", out JsonElement layers) && layers.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement layer in layers.EnumerateArray())
                        if (layer.TryGetProperty("file", out JsonElement file)
                            && file.GetString() is { Length: > 0 } fileName)
                            named.Add(fileName);
                if (root.TryGetProperty("draw_calls", out JsonElement drawCalls)
                    && drawCalls.TryGetProperty("file", out JsonElement trace)
                    && trace.GetString() is { Length: > 0 } traceName)
                    named.Add(traceName);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                // A manifest that cannot be read proves nothing about the frame; say the manifest is the problem.
                missing.Add("manifest.json");
            }
        }

        foreach (string fileName in named.Distinct(StringComparer.Ordinal))
        {
            if (File.Exists(Path.Combine(folder, fileName))) present.Add(fileName);
            else missing.Add(fileName);
        }
        if (!present.Contains(ShotFileName, StringComparer.Ordinal) && !missing.Contains(ShotFileName, StringComparer.Ordinal))
            missing.Add(ShotFileName);
        foreach (string file in System.IO.Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>()
                     .Order(StringComparer.Ordinal))
            if (!present.Contains(file, StringComparer.Ordinal)) present.Add(file);
        present.Sort(StringComparer.Ordinal);
        missing.Sort(StringComparer.Ordinal);

        return new FrameValidation(seq, relative, missing.Count == 0, missing, present, capturedAt, trigger, sceneId);
    }
}

/// <summary>What an export did to fit the bundle budget, so nothing is dropped silently.</summary>
/// <param name="CreatedAtUtc">When the bundle was made.</param>
/// <param name="Bytes">The bundle's size.</param>
/// <param name="DroppedFrames">Frame numbers left out, oldest first.</param>
/// <param name="DroppedLogs">Log generations left out, oldest first.</param>
public sealed record BundleSummary(DateTimeOffset CreatedAtUtc, long Bytes,
                                   IReadOnlyList<int> DroppedFrames, IReadOnlyList<string> DroppedLogs);
