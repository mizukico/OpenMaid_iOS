#if OME_IOS_PLATFORM
using System;
using System.IO;
using Ome.Ios.Diagnostics;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// The runtime's side of <c>IDiagnosticsHost</c> (overlay/godot/Ios/Diagnostics/DiagnosticsSchema.cs): the directory a
/// frame goes in and the build stamp its manifest carries.
/// </summary>
/// <remarks>
/// <para>
/// <b>The split it implements.</b> The frontend produces a frame — the shot, the pass images, the draw trace and the
/// <c>manifest.json</c> — and this class only answers "where" and "what build"; the runtime then reads the manifest
/// back and checks it (<see cref="FrameIndex.ValidateFrame(string,int)"/>). Nothing here writes a manifest: a
/// contributor cannot publish metadata that disagrees with the files, because the runtime validates rather than
/// generates it.
/// </para>
/// <para>
/// <b>Wiring.</b> The frontend's own entry point is <c>Main.EnableIosDiagnostics(IDiagnosticsHost)</c>. From the host:
/// <code>
/// if (IosDiagnosticsHost.Create() is { } diagnosticsHost)
///     main.EnableIosDiagnostics(diagnosticsHost).SceneChangeSampleEvery = 50;
/// </code>
/// <see cref="Create"/> returns null when the package is disabled for this build, so the frontend then refuses
/// captures instead of writing into a guessed directory.
/// </para>
/// <para>
/// This file is compiled into the Godot assembly (see <c>platform/ios/Ome.Platform.Ios.props</c>), so the overlay's
/// <c>Ome.Ios.Diagnostics</c> types must be staged before the iOS build compiles — which they are, through
/// <c>patches/ios/0002-godot-diagnostics-hook.diff</c> and the overlay copy.
/// </para>
/// </remarks>
public sealed class IosDiagnosticsHost : IDiagnosticsHost
{
    private readonly DiagnosticsSession _session;

    /// <summary>The host over one running diagnostics session.</summary>
    public IosDiagnosticsHost(DiagnosticsSession session)
        => _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>The contract's §2 build value, the same one <c>build.txt</c> carries (<c>20261205-1a2b3c4+ci@…</c>).</summary>
    public string BuildStamp => _session.Stamp.StampValue;

    /// <summary>
    /// The next frame's folder (<c>…/frames/NNNN</c>), created, and its number; null refuses the capture — which the
    /// frontend reports as "diagnostics unavailable" rather than writing a half frame somewhere.
    /// </summary>
    /// <remarks>
    /// Numbering and retention stay with the runtime: a request it queued itself (an assertion, the scene sampler) is
    /// honoured first, so a frame the runtime asked for is never displaced by one the frontend asked for.
    /// </remarks>
    public string? NextFrameDirectory(out int seq)
    {
        seq = 0;
        if (!_session.BeginFrame(out CaptureRequest request)) return null;
        seq = request.Seq;
        return Path.Combine(_session.Root, request.RelativeDirectory);
    }

    /// <summary>The host for this process's session, or null when diagnostics are off.</summary>
    public static IosDiagnosticsHost? Create()
        => IosHost.Diagnostics is { } session ? new IosDiagnosticsHost(session) : null;

    /// <summary>
    /// Hands this process's host to the frontend's deferred seam (<c>IosDiagnosticsBootstrap.RegisterHost</c>).
    /// </summary>
    /// <remarks>
    /// The frontend's <c>Main._Ready</c> only wires the triggers (<c>IosDiagnosticsBootstrap.TryEnable</c>), and a
    /// capture asks for the host when a trigger fires, so this registration and <c>_Ready</c> need no ordering. Call it
    /// once the diagnostics session exists — <see cref="IosHost.Start"/> does. With diagnostics disabled the
    /// registration is null, which makes later captures refuse instead of writing into a guessed directory.
    /// </remarks>
    public static void Register() => IosDiagnosticsBootstrap.RegisterHost(Create());
}
#endif
