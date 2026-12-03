#if OME_IOS_PLATFORM
using System;
using Godot;
using Ome.Platform.Ios.Diagnostics;
using Ome.Platform.Ios.Host.Media;
using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// The <c>audio-start</c> beat's observation: it reads what the platform can actually see — the movie sink's heard time and
/// Godot's master-bus peak — and reports the beat only when one of them proves sound.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not "the player started".</b> A started player on a muted device or a silent mix is indistinguishable from a
/// working one, and a probe that answers "ok" from it would make the beat meaningless — the very false-green the prologue
/// work exists to avoid. The sinks read here are the ones that only advance with real audio: the generator's playback
/// position (frames the device consumed) and the mixer's peak level on the bus the sound goes through.
/// </para>
/// <para>
/// <b>Who calls it.</b> The shell, once, after the prologue's first frame (when the prologue's sound should be running):
/// <c>IosHost.ProbeAudioStart()</c>. It reports <c>audio-start ok</c> with the evidence, or <c>fail</c> with the reason —
/// a silent prologue legitimately reports "no audible signal", which is a finding, not a pass.
/// </para>
/// </remarks>
public static class AudioStartProbeHost
{
    /// <summary>Reads the signals and reports the <c>audio-start</c> checkpoint.</summary>
    /// <param name="movieSink">The movie sink in use, when the prologue's sound is a movie's.</param>
    /// <param name="busName">The mixer bus the game's sound goes through.</param>
    /// <returns>The evidence that was reported.</returns>
    public static AudioStartProbe.Evidence Probe(IAudioSink? movieSink = null, string busName = "Master")
    {
        double heard = movieSink is GodotAudioSink sink ? sink.HeardSeconds : 0;
        double busPeak = ReadBusPeakDb(busName);
        AudioStartProbe.Evidence evidence = AudioStartProbe.Decide(heard, busPeak);
        IosHost.ReportPrologueCheckpoint(PrologueCheckpoint.AudioStart, evidence.Observed, evidence.Detail);
        return evidence;
    }

    /// <summary>The loudest channel peak on a bus, in dB; <see cref="AudioStartProbe.SilenceDb"/> when it cannot be read.</summary>
    /// <param name="busName">The bus name, e.g. <c>Master</c>.</param>
    public static double ReadBusPeakDb(string busName)
    {
        int bus = string.IsNullOrWhiteSpace(busName) ? 0 : AudioServer.GetBusIndex(busName);
        if (bus < 0) return AudioStartProbe.SilenceDb;
        float left = AudioServer.GetBusPeakVolumeLeftDb(bus, 0);
        float right = AudioServer.GetBusPeakVolumeRightDb(bus, 0);
        double peak = Math.Max(left, right);
        return double.IsNaN(peak) || double.IsInfinity(peak) ? AudioStartProbe.SilenceDb : peak;
    }
}
#endif
