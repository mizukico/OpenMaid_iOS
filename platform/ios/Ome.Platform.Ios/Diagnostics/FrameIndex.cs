using System.Globalization;
using System.Text.Json;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>One frame as the package can prove it: what its manifest claims, and which of its files are actually there.</summary>
/// <param name="Seq">The frame's number.</param>
/// <param name="RelativeDirectory">Its folder under <c>Diagnostics</c>.</param>
/// <param name="Complete">Every file the manifest names is present and every contract field it must carry is there.</param>
/// <param name="Missing">The files the manifest names but the folder lacks.</param>
/// <param name="Errors">What is wrong with the manifest itself (a missing field, a value outside the contract, a
/// contradiction between <c>layer_order</c> and <c>layers_missing</c>).</param>
/// <param name="Files">The files that are present.</param>
/// <param name="CapturedAtUtc">From the manifest, when it could be read.</param>
/// <param name="Trigger">From the manifest, when it could be read.</param>
/// <param name="SceneId">The scene the manifest names, when it could be read.</param>
public sealed record FrameValidation(
    int Seq,
    string RelativeDirectory,
    bool Complete,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Files,
    string? CapturedAtUtc,
    string? Trigger,
    string? SceneId);

/// <summary>
/// The frame side of the package: <b>reading and checking</b> a frame the frontend wrote, keeping the newest
/// <see cref="DiagnosticsOptions.MaxFrames"/> of them, and summarising all of it in <c>index.json</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Who writes what.</b> The frontend writes a frame's files — <c>shot.png</c>, the <c>pass-*.png</c> images,
/// <c>drawtrace.jsonl</c> and <c>manifest.json</c> — through <c>IDiagnosticsHost.NextFrameDirectory</c>. The runtime
/// never writes a manifest (the team's split of responsibilities): it validates the one it is given, so a contributor
/// cannot silently publish a frame whose manifest disagrees with its files.
/// </para>
/// <para>
/// A frame in the package is therefore either complete or says exactly what is wrong with it: a missing file, a
/// missing contract field, or a layer listed both as drawn and as missing. A half-written frame must not read as a
/// whole one, because a user's report would then be built on it.
/// </para>
/// </remarks>
public static class FrameIndex
{
    /// <summary>The folder the contract names.</summary>
    public const string FramesFolder = "frames";

    /// <summary>The summary file the contract names.</summary>
    public const string IndexFileName = "index.json";

    /// <summary>The final composited frame.</summary>
    public const string ShotFileName = "shot.png";

    /// <summary>The ordered drawing calls of one frame.</summary>
    public const string DrawTraceFileName = "drawtrace.jsonl";

    /// <summary>The frame's metadata, written by the frontend.</summary>
    public const string ManifestFileName = "manifest.json";

    /// <summary>The three trigger values of the contract.</summary>
    private static readonly string[] Triggers = ["manual", "assert", "scene_change"];

    /// <summary>
    /// Reads and checks <c>frames/NNNN/</c>: the manifest's fields, the files it names, and whether it contradicts
    /// itself. A missing folder is reported as one whose manifest is missing rather than throwing, so a caller can
    /// summarise a whole package without special cases.
    /// </summary>
    public static FrameValidation ValidateFrame(string diagnosticsDirectory, int seq)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticsDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(seq, 1);
        string name = seq.ToString("0000", CultureInfo.InvariantCulture);
        string folder = Path.Combine(diagnosticsDirectory, FramesFolder, name);
        string relative = Path.Combine(FramesFolder, name);
        return Validate(diagnosticsDirectory, folder, relative, seq);
    }

    /// <summary>Every frame folder, oldest first, with the files it names and the problems it has.</summary>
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
            frames.Add(Validate(diagnosticsDirectory, folder, Path.Combine(FramesFolder, name), seq));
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
    /// Writes <c>index.json</c>: every frame with its completeness and problems, plus the build and data identity a
    /// reader needs to know whether the report is even about this build.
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
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = true,
                   Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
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
                // Additive field: the contract's §4 lists the manifest's fields but not this report of what is wrong
                // with one; docs/ios/DIAGNOSTICS.md proposes "errors" for index.json (awaiting the schema owner).
                json.WriteStartArray("errors");
                foreach (string error in frame.Errors) json.WriteStringValue(error);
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
                // them. docs/ios/DIAGNOSTICS.md proposes it as index.json's "saves" (awaiting the schema owner).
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

    private static FrameValidation Validate(string diagnosticsDirectory, string folder, string relative, int seq)
    {
        var present = new List<string>();
        var missing = new List<string>();
        var errors = new List<string>();
        string manifestPath = Path.Combine(folder, ManifestFileName);

        string? capturedAt = null;
        string? trigger = null;
        string? sceneId = null;
        var named = new List<string>();

        if (!File.Exists(manifestPath))
        {
            missing.Add(ManifestFileName);
        }
        else
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    errors.Add("manifest is not a JSON object");
                }
                else
                {
                    RequireString(root, "captured_at_utc", out capturedAt, errors);
                    RequireString(root, "build", out _, errors);
                    if (RequireString(root, "trigger", out trigger, errors)
                        && !Triggers.Contains(trigger, StringComparer.Ordinal))
                        errors.Add($"trigger '{trigger}' is not one of {string.Join("/", Triggers)}");

                    if (root.TryGetProperty("seq", out JsonElement seqElement)
                        && seqElement.TryGetInt32(out int manifestSeq))
                    {
                        if (manifestSeq != seq)
                            errors.Add($"manifest seq {manifestSeq} does not match folder {seq}");
                    }
                    else
                    {
                        errors.Add("manifest field 'seq' is missing or not a number");
                    }

                    if (root.TryGetProperty("scene", out JsonElement scene) && scene.ValueKind == JsonValueKind.Object)
                    {
                        RequireString(scene, "id", out sceneId, errors, "scene.");
                        RequireString(scene, "mode", out _, errors, "scene.");
                        RequireString(scene, "script", out _, errors, "scene.");
                    }
                    else
                    {
                        errors.Add("manifest field 'scene' is missing or not an object");
                    }

                    var order = new List<string>();
                    if (root.TryGetProperty("layer_order", out JsonElement layerOrder)
                        && layerOrder.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement layer in layerOrder.EnumerateArray())
                            if (layer.GetString() is { Length: > 0 } name) order.Add(name);
                        if (order.Count == 0) errors.Add("manifest field 'layer_order' is empty");
                    }
                    else
                    {
                        errors.Add("manifest field 'layer_order' is missing or not an array");
                    }

                    var missingLayers = new List<string>();
                    if (root.TryGetProperty("layers_missing", out JsonElement layersMissing)
                        && layersMissing.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement layer in layersMissing.EnumerateArray())
                            if (layer.GetString() is { Length: > 0 } name) missingLayers.Add(name);
                    }
                    else
                    {
                        errors.Add("manifest field 'layers_missing' is missing or not an array");
                    }

                    // A layer cannot be both drawn and absent: that is the contradiction that would make the pass
                    // images unreadable as evidence.
                    foreach (string name in missingLayers)
                        if (order.Contains(name, StringComparer.Ordinal))
                            errors.Add($"layer '{name}' is in layer_order and in layers_missing");

                    if (root.TryGetProperty("layers", out JsonElement layers) && layers.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement layer in layers.EnumerateArray())
                        {
                            if (layer.ValueKind != JsonValueKind.Object)
                            {
                                errors.Add("manifest field 'layers' holds an entry that is not an object");
                                continue;
                            }
                            RequireString(layer, "name", out _, errors, "layers[].");
                            if (RequireString(layer, "file", out string? file, errors, "layers[].")
                                && file is { Length: > 0 })
                                named.Add(file);
                        }
                    }
                    else
                    {
                        errors.Add("manifest field 'layers' is missing or not an array");
                    }

                    // A capture that had no shot names it as null (headless, minimized): that is a missing file, not a
                    // manifest error — the frontend is allowed to report it honestly.
                    if (root.TryGetProperty("shot", out JsonElement shotElement))
                    {
                        if (shotElement.ValueKind == JsonValueKind.String
                            && shotElement.GetString() is { Length: > 0 } shotName)
                            named.Add(shotName);
                        else
                            missing.Add(ShotFileName);
                    }
                    else
                    {
                        errors.Add("manifest field 'shot' is missing");
                    }

                    if (root.TryGetProperty("viewport", out JsonElement viewport)
                        && viewport.ValueKind == JsonValueKind.Object)
                    {
                        RequireNumber(viewport, "w", errors, "viewport.");
                        RequireNumber(viewport, "h", errors, "viewport.");
                    }
                    else
                    {
                        errors.Add("manifest field 'viewport' is missing or not an object");
                    }

                    if (root.TryGetProperty("draw_calls", out JsonElement drawCalls)
                        && drawCalls.ValueKind == JsonValueKind.Object)
                    {
                        if (RequireString(drawCalls, "file", out string? trace, errors, "draw_calls.")
                            && trace is { Length: > 0 })
                            named.Add(trace);
                        RequireNumber(drawCalls, "count", errors, "draw_calls.");
                    }
                    else
                    {
                        errors.Add("manifest field 'draw_calls' is missing or not an object");
                    }
                }
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"manifest could not be read: {error.GetType().Name}");
            }
        }

        foreach (string fileName in named.Distinct(StringComparer.Ordinal))
        {
            if (File.Exists(Path.Combine(folder, fileName))) present.Add(fileName);
            else missing.Add(fileName);
        }
        foreach (string file in System.IO.Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>()
                     .Order(StringComparer.Ordinal))
            if (!present.Contains(file, StringComparer.Ordinal)) present.Add(file);
        present.Sort(StringComparer.Ordinal);
        missing.Sort(StringComparer.Ordinal);

        return new FrameValidation(
            seq, relative,
            Complete: missing.Count == 0 && errors.Count == 0,
            Missing: missing,
            Errors: errors,
            Files: present,
            CapturedAtUtc: capturedAt,
            Trigger: trigger,
            SceneId: sceneId);
    }

    private static bool RequireString(JsonElement parent, string name, out string? value,
                                      List<string> errors, string prefix = "")
    {
        value = null;
        if (parent.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return true;
        }
        errors.Add($"manifest field '{prefix}{name}' is missing or not a string");
        return false;
    }

    private static bool RequireNumber(JsonElement parent, string name, List<string> errors, string prefix = "")
    {
        if (parent.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.Number)
            return true;
        errors.Add($"manifest field '{prefix}{name}' is missing or not a number");
        return false;
    }
}

/// <summary>What an export did to fit the bundle budget, so nothing is dropped silently.</summary>
/// <param name="CreatedAtUtc">When the bundle was made.</param>
/// <param name="Bytes">The size of the files inside the bundle.</param>
/// <param name="DroppedFrames">Frame numbers left out, oldest first.</param>
/// <param name="DroppedLogs">Log generations left out, oldest first.</param>
public sealed record BundleSummary(DateTimeOffset CreatedAtUtc, long Bytes,
                                   IReadOnlyList<int> DroppedFrames, IReadOnlyList<string> DroppedLogs);
