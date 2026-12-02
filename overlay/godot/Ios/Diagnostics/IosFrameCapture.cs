using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Godot;
using Ome.Engine.Devices;

namespace Ome.Ios.Diagnostics;

/// <summary>
/// One diagnostics frame of contract §1: the shot, one pass image per composite layer, the draw trace and the manifest.
/// The runtime calls in through <see cref="DiagnosticsTriggers"/>; everything here happens on the main thread, inside
/// one frame, so the images all show the same composition.
/// </summary>
public static class IosFrameCapture
{
    /// <summary>The running <see cref="Main"/>, set by <c>EnableIosDiagnostics</c>. The engine keeps one game per
    /// process, so one slot is exact.</summary>
    public static Main? Instance { get; set; }

    public static DiagnosticsCaptureResult? Run(IDiagnosticsHost host, DiagnosticsTrigger trigger, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(log);
        Main? main = Instance;
        if (main == null || !GodotObject.IsInstanceValid(main))
        {
            log("[diag] capture refused: no running Main");
            return null;
        }
        string? directory = host.NextFrameDirectory(out int seq);
        if (string.IsNullOrEmpty(directory))
        {
            log("[diag] capture refused: the runtime gave no frame directory");
            return null;
        }
        Directory.CreateDirectory(directory);

        long before = GC.GetTotalMemory(false);
        var clock = Stopwatch.StartNew();
        var files = new List<string>(8);
        var timings = new StringBuilder();
        var actualLayers = new List<string>();
        var layersJson = new JsonArray();

        FrameDescription? frame = main.DiagnosticsLastFrame;
        // The shot is forced too: the pass images are drawn after a visibility change, so a shot taken from the
        // previous composition would put two different frames in one directory (contract §1: one composition).
        Image? shot = main.DiagnosticsCaptureViewport(forceDraw: true);
        if (shot != null)
            Save(shot, Path.Combine(directory, DiagnosticsSchema.ShotFile), files);
        else
            log("[diag] no shot: the viewport returned no image (headless, minimized, or the frame had not drawn)");
        timings.Append("shot=").Append(clock.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture));

        // Contract §1: one pass per composite layer, made by hiding the others. The restore runs even when a save
        // throws, because a hidden layer left behind is a visible bug.
        long isolationStart = clock.ElapsedMilliseconds;
        using (new LayerIsolation.Restore(main))
        {
            foreach (LayerIsolation.LayerGroup group in LayerIsolation.Enumerate(main))
            {
                long started = clock.ElapsedMilliseconds;
                LayerIsolation.Isolate(main, group);
                Image? pass = main.DiagnosticsCaptureViewport(forceDraw: true);
                long cost = clock.ElapsedMilliseconds - started;
                if (pass == null)
                {
                    log($"[diag] layer '{group.Name}': no image, no file");
                    continue;
                }
                string fileName = DiagnosticsSchema.PassFileName(group.Name);
                Save(pass, Path.Combine(directory, fileName), files);
                actualLayers.Add(group.Name);
                layersJson.Add((JsonNode)new JsonObject
                {
                    ["name"] = group.Name,
                    ["file"] = fileName,
                    ["visible"] = true,
                });
                timings.Append(" pass-").Append(group.Name).Append('=')
                       .Append(cost.ToString(CultureInfo.InvariantCulture)).Append("ms");
            }
        }
        timings.Append(" isolation=").Append((clock.ElapsedMilliseconds - isolationStart).ToString(CultureInfo.InvariantCulture));
        // The last pass left one layer visible; draw the restored tree now, so the player never sees the isolated
        // composition for a frame (contract §1: no permanent visibility side effect; the transient one is avoided too).
        RenderingServer.ForceDraw();

        // Contract §5: the ordered draws of the frame being shown, with readable resource names.
        (string trace, int drawCount, bool truncated) =
            DrawTrace.Write(frame, main.DiagnosticsTextureName);
        // Contract §7's front-end acceptance: the line count must be the draw count. Check the written text itself,
        // not only the counter the writer returned, so a formatting bug cannot pass as a correct trace.
        int written = DrawTrace.CountLines(trace);
        if (written != drawCount)
            log($"[diag] drawtrace mismatch: wrote {written} line(s) but counted {drawCount} draw(s)");
        string tracePath = Path.Combine(directory, DiagnosticsSchema.DrawTraceFile);
        File.WriteAllText(tracePath, trace, new UTF8Encoding(false));
        files.Add(tracePath);

        // Contract §1/§4: a layer the engine does not have is named as missing, never faked with an empty image.
        var missing = new List<string>();
        foreach (string expected in DiagnosticsSchema.ExpectedLayerNames)
            if (!actualLayers.Exists(actual => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)))
                missing.Add(expected);

        var viewport = main.DiagnosticsViewport();
        var manifest = new JsonObject
        {
            ["seq"] = seq,
            ["captured_at_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["trigger"] = trigger.ToContract(),
            ["build"] = host.BuildStamp,
            ["scene"] = SceneJson(main.DiagnosticsScene()),
            ["layer_order"] = NamesArray(actualLayers),
            ["layers"] = layersJson,
            ["layers_missing"] = NamesArray(missing),
            ["shot"] = shot != null ? DiagnosticsSchema.ShotFile : null,
            ["viewport"] = new JsonObject
            {
                ["w"] = viewport.Width,
                ["h"] = viewport.Height,
                ["scale"] = viewport.Scale,
            },
            ["draw_calls"] = new JsonObject
            {
                ["file"] = DiagnosticsSchema.DrawTraceFile,
                ["count"] = drawCount,
                ["truncated"] = truncated,
            },
        };
        string manifestPath = Path.Combine(directory, DiagnosticsSchema.ManifestFile);
        File.WriteAllText(manifestPath, manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                          new UTF8Encoding(false));
        files.Add(manifestPath);

        clock.Stop();
        long after = GC.GetTotalMemory(false);
        log($"[diag] timings frame {seq:0000}: {timings} total={clock.Elapsed.TotalMilliseconds:0.0}ms");
        return new DiagnosticsCaptureResult(seq, directory, files, drawCount, truncated, missing,
                                            clock.Elapsed.TotalMilliseconds, before, after);
    }

    private static JsonArray NamesArray(IReadOnlyList<string> names)
    {
        var array = new JsonArray();
        foreach (string name in names) array.Add((JsonNode?)JsonValue.Create(name));
        return array;
    }

    private static JsonObject SceneJson(DiagnosticsScene scene) => new()
    {
        ["id"] = scene.Id,
        ["mode"] = scene.Mode,
        ["chapter"] = scene.Chapter,
        ["script"] = scene.Script,
    };

    private static void Save(Image image, string path, List<string> files)
    {
        Error error = image.SavePng(path);
        if (error != Error.Ok) throw new IOException($"saving {path} failed: {error}");
        files.Add(path);
    }
}
