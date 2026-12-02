using System;
using System.IO;
using Ome.Platform.Ios.Diagnostics;
#if OME_IOS_PLATFORM
using Ome.Platform.Ios.Host;
#endif

namespace Ome.Ios.Diagnostics;

/// <summary>
/// The host's diagnostics actions, as the debug page calls them: a manual frame and the export zip. Compiled into the
/// game assembly next to the host (the platform props links <c>Host/*.cs</c>), so it calls <c>IosHost</c> directly;
/// a build without the platform layer answers "not wired" instead of failing to compile.
/// </summary>
public sealed class IosDiagnosticsActions : IDiagnosticsActions
{
    /// <summary>Whether the runtime diagnostics package is running.</summary>
    public bool IsAvailable
    {
        get
        {
#if OME_IOS_PLATFORM
            return IosHost.IsRunning && IosHost.Diagnostics is not null;
#else
            return false;
#endif
        }
    }

    /// <summary>Asks the engine for one frame (the capture completes after the next draw).</summary>
    /// <param name="reason">Why the capture was asked for.</param>
    /// <returns>The line to show on the debug page.</returns>
    public DiagnosticsActionResult RequestCapture(string reason)
    {
#if OME_IOS_PLATFORM
        if (!IsAvailable)
        {
            return DiagnosticsActionResult.Failure("诊断包未启动：运行时还没有初始化诊断（或该构建关闭了它）。");
        }
        IosHost.RequestCapture(CaptureTrigger.Manual, reason);
        return DiagnosticsActionResult.Success("已请求抓帧：下一次绘制完成后取图，日志里会写 frame 编号。");
#else
        return DiagnosticsActionResult.Failure("诊断未接入：这个包只有壳，没有运行时的诊断包。");
#endif
    }

    /// <summary>Packs the diagnostics directory and returns the zip path.</summary>
    /// <returns>The zip path, or a failure with the reason.</returns>
    public DiagnosticsActionResult Export()
    {
#if OME_IOS_PLATFORM
        if (IosHost.Diagnostics is not { } diagnostics)
        {
            return DiagnosticsActionResult.Failure("诊断包未启动：运行时还没有初始化诊断，无法导出。");
        }
        try
        {
            BundleResult result = diagnostics.Export();
            return DiagnosticsActionResult.Success(
                $"已导出 {Path.GetFileName(result.Path)}（{new FileInfo(result.Path).Length / 1024} KiB）", result.Path);
        }
        catch (Exception error)
        {
            return DiagnosticsActionResult.Failure($"导出失败：{error.GetType().Name}: {error.Message}");
        }
#else
        return DiagnosticsActionResult.Failure("诊断未接入：这个包只有壳，没有运行时的诊断包，无法导出。");
#endif
    }
}
