#if OME_IOS_PLATFORM
using System;
using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// Registers the host's <see cref="IEngineLauncher"/> in <see cref="EngineLaunchBridge"/> when the platform layer starts,
/// and takes it out when the app stops.
/// </summary>
/// <remarks>
/// <para>
/// The shell reads <see cref="EngineLaunchBridge.Current"/> when the player picks a game. A missing registration is a
/// legitimate state (the shell shows its yellow "引擎未接入" line), so this registrar never throws: a host that cannot build
/// the launcher leaves the slot empty rather than breaking startup.
/// </para>
/// <para>
/// Registration is idempotent: calling <see cref="Register"/> twice replaces the previous registration, and
/// <see cref="Unregister"/> only clears the slot if it still holds this host's launcher — a newer registration is never
/// clobbered (see <see cref="EngineLaunchRegistration"/>).
/// </para>
/// </remarks>
public static class EngineLaunchHost
{
    private static EngineLaunchRegistration? _registration;

    /// <summary>Whether this host currently owns the bridge slot.</summary>
    public static bool IsRegistered => _registration is not null;

    /// <summary>
    /// Installs the launcher that wraps <see cref="EngineIntegration.StartEngine"/>. Every attempt is logged with the same
    /// words the screen shows, so a device report can match the two.
    /// </summary>
    /// <param name="log">The platform log; the launch line goes to channel <c>engine</c>.</param>
    public static void Register(PlatformLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        Unregister();
        var launcher = new EngineLauncher(EngineIntegration.StartEngine,
                                          line => log.Info("engine", line));
        _registration = EngineLaunchRegistration.Install(launcher);
        log.Info("engine", "launch-bridge=registered");
    }

    /// <summary>Removes this host's launcher from the slot, restoring whatever was there before (idempotent).</summary>
    public static void Unregister()
    {
        _registration?.Dispose();
        _registration = null;
    }
}
#endif
