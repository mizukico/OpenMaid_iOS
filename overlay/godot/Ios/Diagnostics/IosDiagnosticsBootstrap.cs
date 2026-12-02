using System;

namespace Ome.Ios.Diagnostics;

/// <summary>
/// The host's one call into the diagnostics front end, and the seam the runtime's <see cref="IDiagnosticsHost"/>
/// adapter plugs into. The host patch (patches/ios/0002-godot-diagnostics-hook.diff) only calls
/// <see cref="TryEnable"/>; where the frame directory and the build stamp come from is the runtime's business
/// (platform/ios/Host), so the adapter is registered here rather than constructed here.
/// </summary>
/// <remarks>
/// Registration is deferred: <see cref="TryEnable"/> runs in <c>Main._Ready</c>, the runtime may register before or
/// after it, and a capture only asks for the host when a trigger fires. So no ordering between the two is required,
/// and a build whose runtime never registers simply refuses captures with a log line instead of writing half a frame.
/// </remarks>
public static class IosDiagnosticsBootstrap
{
    private static IDiagnosticsHost? _host;

    /// <summary>The host the runtime registered, or null when this build has no diagnostics package.</summary>
    public static IDiagnosticsHost? Host => _host;

    /// <summary>
    /// Called once by the runtime's adapter (from <c>platform/ios/Host</c>, after its diagnostics session exists).
    /// A null host unregisters, which makes later captures refuse rather than write to a guessed directory.
    /// </summary>
    public static void RegisterHost(IDiagnosticsHost? host) => _host = host;

    /// <summary>
    /// Wire the three diagnostics triggers to the running game. Idempotent: a second call (a reload, a second scene)
    /// keeps the triggers already wired instead of replacing them.
    /// </summary>
    public static bool TryEnable(Main main)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (main.IosDiagnostics != null) return false;
        main.EnableIosDiagnostics(() => _host);
        return true;
    }
}
