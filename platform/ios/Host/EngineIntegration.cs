#if OME_IOS_PLATFORM
using System;
using System.Collections.Generic;
using System.IO;
using Ome.Platform.Ios.Engine;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// The evidence that the engine is running as a NativeAOT image rather than as a JIT-hosted assembly, written to the
/// app's log at startup.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is started here.</b> On iOS the entry point is not ours to write: Godot's .NET module finds no
/// <c>hostfxr</c> and no <c>coreclr</c> in the exported package, so it takes its third route — it opens
/// <c>OME.dylib</c> (the NativeAOT product, embedded as a framework) and calls
/// <see cref="EngineIdentity.GodotEntryPoint"/> from it (<c>modules/mono/mono_gd/gd_mono.cpp:492-520</c> at Godot 4.7).
/// This file only records what that path looks like once our code runs, because the first thing a device report needs is
/// the difference between "the engine was never loaded" and "it loaded and then failed".
/// </para>
/// <para>
/// The rules live in <see cref="EngineIdentity"/>, which a development host can exercise; this file is the host's two
/// calls into it.
/// </para>
/// </remarks>
public static class EngineIntegration
{
    /// <summary>The symbol Godot resolves in the NativeAOT library; recorded here so a report names it.</summary>
    public const string GodotEntryPoint = EngineIdentity.GodotEntryPoint;

    /// <summary>How this process loaded the engine, read once.</summary>
    public static EngineIdentity Identity { get; } = EngineIdentity.FromProcess();

    /// <summary>Whether this process runs without a JIT: the property the whole iOS design rests on.</summary>
    public static bool IsNativeAot => Identity.IsNativeAot;

    /// <summary>The entry assembly's file location; empty under NativeAOT, a path under a JIT host.</summary>
    public static string EntryAssemblyLocation => Identity.EntryAssemblyLocation;

    /// <summary>The runtime's own description, for the log and the diagnostics package.</summary>
    public static string RuntimeDescription => Identity.Runtime;

    /// <summary>The lines a launch records: how the engine was loaded, not that it was started by us.</summary>
    public static IReadOnlyList<string> Describe(string? engineVersion = null) => Identity.Describe(engineVersion);

    /// <summary>Writes <see cref="Describe"/> to the platform log, once, at startup.</summary>
    public static void LogStartup(PlatformLog log, string? engineVersion = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Info("engine", Identity.Summary);
        foreach (string line in Identity.Describe(engineVersion)) log.Info("engine", line);
        if (Identity.Warning is { } warning) log.Warning("engine", warning);
    }

    /// <summary>
    /// The engine's start entry for the shell's game library: is an engine actually in this process, and is this root one
    /// it can play?
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What "start" means on iOS.</b> The engine does not start when the player taps a game: it is loaded once, before
    /// any scene, when Godot's .NET module opens the NativeAOT image and calls
    /// <see cref="EngineIdentity.GodotEntryPoint"/> (<c>gd_mono.cpp:492-520</c>). The launcher therefore answers two
    /// questions about the process it is running in: is this the AOT image (the engine is in the build), and does the game
    /// root still exist. A managed shell — the Phase-1 spike, or a build whose engine was not packaged — answers "no engine
    /// in this build", which the library shows in yellow, not as a failure.
    /// </para>
    /// <para>
    /// The identifier is the same fact the startup log records (<c>aot=…</c>, <c>runtime=…</c>), so the screen, the launch
    /// line and the startup lines cannot disagree about whether the engine is there.
    /// </para>
    /// </remarks>
    /// <param name="gameRoot">The directory the import check accepted.</param>
    /// <returns>Started with an identifier, NotAvailable when the build has no engine image, or Failed with the reason.</returns>
    public static EngineStartReport StartEngine(string gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot))
            return EngineStartReport.Failed("没有给出游戏目录。", "gameRoot was empty");

        EngineImageFacts facts = ObserveEngineImage(gameRoot);
        return EngineEvidence.Decide(facts, gameRoot);
    }

    /// <summary>
    /// Gathers what <see cref="EngineEvidence"/> judges: this process's AOT fact, where the engine image is, whether it
    /// exports Godot's entry point, whether the engine's assembly is loaded, and whether the root is still there.
    /// </summary>
    /// <remarks>
    /// The AOT fact alone is not the engine: Godot publishes the <i>game project's</i> assembly as an AOT image too, so a
    /// shell build is an AOT process as well. The engine's own export table is the part that cannot be faked — it is the
    /// symbol Godot calls into the engine image (<c>gd_mono.cpp:517</c>), and it is the same symbol the published image's
    /// <c>nm</c> assertion looks for.
    /// </remarks>
    /// <param name="gameRoot">The directory the player picked.</param>
    private static EngineImageFacts ObserveEngineImage(string gameRoot)
    {
        string expected = Path.Combine(AppContext.BaseDirectory, "Frameworks", "OME.framework", "OME");
        string? image = File.Exists(expected)
            ? expected
            : File.Exists(Path.Combine(AppContext.BaseDirectory, "OME.dylib"))
                ? Path.Combine(AppContext.BaseDirectory, "OME.dylib")
                : expected;

        bool exists = File.Exists(image);
        return new EngineImageFacts(
            ProcessIsAot: IsNativeAot,
            Runtime: RuntimeDescription,
            EngineImagePath: image,
            ImageExists: exists,
            ImageExportsEntryPoint: exists && ExportsEntryPoint(image),
            EngineAssemblyLoaded: EngineAssemblyIsLoaded(),
            GameRootExists: Directory.Exists(gameRoot));
    }

    /// <summary>Whether the image at <paramref name="imagePath"/> exports <see cref="EngineEvidence.EntryPoint"/>.</summary>
    private static bool ExportsEntryPoint(string imagePath)
    {
        try
        {
            if (!System.Runtime.InteropServices.NativeLibrary.TryLoad(imagePath, out IntPtr handle)) return false;
            return System.Runtime.InteropServices.NativeLibrary.TryGetExport(
                handle, EngineEvidence.EntryPoint, out _);
        }
        catch (Exception)
        {
            // An image that cannot be opened is "no evidence", which the rule reports as packaged-but-broken.
            return false;
        }
    }

    /// <summary>Whether the engine's own assembly (<c>OME</c>) is loaded; supporting evidence, not a gate.</summary>
    private static bool EngineAssemblyIsLoaded()
    {
        foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(assembly.GetName().Name, "OME", StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
#endif
