using System;
using System.Collections.Generic;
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
/// <remarks>
/// The app directory comes from <see cref="AppLocation"/>, never from <c>GlobalizePath("res://")</c>: on an exported iOS
/// build that answer is empty, which made two of these probes throw or write to the working directory on the device run
/// of 2026-12-02. Everything that can be decided from paths lives in <see cref="BundleProbes"/> and is unit-tested; this
/// file adds the one probe that has to ask the engine.
/// </remarks>
public static class BundleProbe
{
    /// <summary>The scene the VFS probe opens: the project's main scene, as the export preset names it.</summary>
    public const string MainScene = "res://Main.tscn";

    public static IReadOnlyList<ProbeResult> Run(AppLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var results = new List<ProbeResult>();

        results.Add(ReadVfs(location));
        results.Add(BundleProbes.PackPresent(location));
        results.Add(Probes.TimedDiagnostic("bundle.loose-file-view",
            () => BundleProbes.LooseFileDetail(location, "Main.tscn")));
        results.Add(BundleProbes.WritePerLayout(location));

        return results;
    }

    /// <summary>
    /// <c>bundle.read-vfs</c>: can the engine load its main scene from the pack?
    /// </summary>
    /// <remarks>
    /// An exported project stores the scene <b>remapped</b>: <c>Main.tscn</c> is a stub and the scene itself becomes
    /// <c>.godot/exported/…/export-*-Main.scn</c>. <see cref="GodotFileAccess.FileExists"/> does not follow that remap,
    /// so asking it "is Main.tscn there?" reports absent for a scene that loads perfectly — that was the first device
    /// FAIL. The question is answered by <see cref="ResourceLoader.Exists"/> plus a real load and instantiation; the
    /// FileAccess and <c>.remap</c> answers are recorded beside it as evidence, not as the verdict.
    /// </remarks>
    private static ProbeResult ReadVfs(AppLocation location)
    {
        if (!location.Resolved) return BundleProbes.NeedsDirectory("bundle.read-vfs", location);

        return Probes.TimedVerdict("bundle.read-vfs", () =>
        {
            bool loadable = ResourceLoader.Exists(MainScene);
            string seen = $"ResourceLoader.Exists={loadable}, FileAccess={GodotFileAccess.FileExists(MainScene)}, "
                          + $".remap={GodotFileAccess.FileExists(MainScene + ".remap")}";
            if (!loadable)
            {
                return new ProbeVerdict(false,
                    $"{MainScene} is not loadable through the engine VFS ({seen}); the scene was never packed, "
                    + "or the pack beside the executable is not the one this build runs");
            }

            PackedScene? packed = ResourceLoader.Load<PackedScene>(MainScene);
            if (packed is null)
            {
                return new ProbeVerdict(false, $"{MainScene}: ResourceLoader.Load<PackedScene> returned null ({seen})");
            }

            Node instance;
            try
            {
                instance = packed.Instantiate();
            }
            catch (Exception error)
            {
                return new ProbeVerdict(false,
                    $"{MainScene}: instantiate threw {error.GetType().Name}: {error.Message} ({seen})");
            }

            try
            {
                int children = instance.GetChildCount();
                string path = instance.SceneFilePath;
                return new ProbeVerdict(true,
                    $"{MainScene}: loaded and instantiated through the engine VFS ({children} children, "
                    + $"scene-path='{path}'; {seen})");
            }
            finally
            {
                instance.Free();
            }
        });
    }
}
