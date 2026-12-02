using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Godot;
using SpikeCore;

// System.IO is imported for the sandbox checks and it also has a FileAccess type; the engine one is
// what the VFS probe needs, so it gets an explicit alias.
using GodotFileAccess = Godot.FileAccess;

namespace Spike;

/// <summary>
/// The bundle probes, which need the engine: an exported Godot app keeps its data inside a .pck, so
/// the honest question is "can the engine read res://" (the VFS), not "is there a loose file next to
/// the executable". On iOS the app may also be running from LiveContainer's writable data container
/// instead of a system bundle, so writability is compared against the detected layout.
/// </summary>
public static class BundleProbe
{
    public static IReadOnlyList<ProbeResult> Run(string appDirectory)
    {
        var results = new List<ProbeResult>();

        results.Add(Probes.Timed("bundle.read-vfs", () =>
        {
            const string resource = "res://Main.tscn";
            if (!GodotFileAccess.FileExists(resource))
            {
                throw new InvalidOperationException($"{resource} is not in the pack");
            }

            using var file = GodotFileAccess.Open(resource, GodotFileAccess.ModeFlags.Read);
            if (file is null)
            {
                throw new InvalidOperationException($"open failed: {GodotFileAccess.GetOpenError()}");
            }

            return $"{resource} readable through the engine VFS, {file.GetLength()} bytes";
        }));

        results.Add(Probes.Timed("bundle.pack-present", () =>
        {
            var packs = Directory.GetFiles(appDirectory, "*.pck");
            if (packs.Length == 0)
            {
                throw new InvalidOperationException($"no .pck next to the executable in {appDirectory}");
            }

            var info = new FileInfo(packs[0]);
            return $"{info.Name}, {info.Length} bytes, in {appDirectory}";
        }));

        results.Add(Probes.TimedDiagnostic("bundle.loose-file-view", () =>
        {
            // Recorded, not asserted: the .pck is why a plain File.Exists looks at nothing. Knowing
            // this is what keeps a later "the resource is missing" report from being misread.
            var loose = Path.Combine(appDirectory, "Main.tscn");
            var exists = File.Exists(loose);
            return exists
                ? $"a loose Main.tscn also exists at {loose}"
                : $"no loose Main.tscn at {loose} - expected, the data ships inside the .pck";
        }));

        results.Add(WritePerLayout(appDirectory));

        return results;
    }

    private static ProbeResult WritePerLayout(string appDirectory)
    {
        var watch = Stopwatch.StartNew();
        var layout = LayoutDetector.Detect(OS.GetExecutablePath(), appDirectory);
        var expectedWritable = LayoutDetector.ExpectsWritableBundle(layout);

        var wrote = false;
        Exception? failure = null;
        try
        {
            var target = Path.Combine(appDirectory, "probe-write.txt");
            File.WriteAllText(target, "x");
            File.Delete(target);
            wrote = true;
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        watch.Stop();
        var expected = expectedWritable ? "writable" : "read-only";
        var observed = wrote ? "writable" : "read-only";
        var detail = $"layout={layout} expects {expected}, observed {observed}";
        if (!wrote && failure is not null)
        {
            detail += $" ({failure.GetType().Name})";
        }

        return new ProbeResult
        {
            Name = "bundle.write-per-layout",
            Ok = wrote == expectedWritable,
            Detail = wrote == expectedWritable
                ? detail + "; " + LayoutDetector.Describe(layout)
                : detail + "; UNEXPECTED for this layout, reported as a failure",
            ElapsedMs = watch.ElapsedMilliseconds,
        };
    }
}
