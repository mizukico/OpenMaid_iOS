#if OME_IOS_PLATFORM
using System;
using System.Collections.Generic;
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
}
#endif
