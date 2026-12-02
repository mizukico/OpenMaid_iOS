namespace Ome.Platform.Ios.Media;

/// <summary>What one picture should be decoded into, and why.</summary>
/// <param name="SourceWidth">The AGF entry's width.</param>
/// <param name="SourceHeight">The AGF entry's height.</param>
/// <param name="Width">The width to decode/upload at.</param>
/// <param name="Height">The height to decode/upload at.</param>
/// <param name="Scale">1.0 when unchanged, otherwise the factor applied (both edges).</param>
/// <param name="RgbaBytes">The decoded size at the target edges: <c>width * height * 4</c>.</param>
public readonly record struct ImagePlan(int SourceWidth, int SourceHeight, int Width, int Height, double Scale, int RgbaBytes)
{
    /// <summary>Whether the plan shrinks the picture.</summary>
    public bool Downsampled => Scale < 1.0;
}

/// <summary>
/// The picture budget of `PERF-BUDGET-2026-12-02.md` §3: decode nothing above the library's largest picture unchanged, keep a
/// long edge at 2048, and cache by <b>bytes</b> with the conservative 1,500 MiB ceiling.
/// </summary>
/// <remarks>
/// <para>
/// The library's largest AGF is 2048×1152 = 2,359,296 px, so the "leave it alone" threshold is exactly that. Anything
/// larger (a future release, a mod) is scaled by <c>sqrt(2,359,296 / (w*h))</c> and then, if the long edge still exceeds
/// 2048, by <c>2048 / longEdge</c>.
/// </para>
/// <para>
/// <b>MiB, not MB.</b> The budget's picture counts are quoted as "666 × 1024×576" and "166 × 2048×1152"; 2,359,296 B is
/// 2.25 MiB and 1,500 / 2.25 = 666.7, so the ceiling is 1,500 MiB = 1,572,864,000 B. (The memory ceiling in
/// <c>PerformanceCounters</c> uses decimal MB, because "4.4 GB" in the same document is decimal.)
/// </para>
/// </remarks>
public static class ImageBudget
{
    /// <summary>The largest picture in the target data: 2048×1152; at or below it nothing is scaled.</summary>
    public const int MaxDecodePixels = 2_359_296;

    /// <summary>The longest edge an upload may have.</summary>
    public const int MaxLongEdge = 2048;

    /// <summary>Conservative ceiling for decoded RGBA: 1,500 MiB (≈666 pictures at 1024×576).</summary>
    public const long ConservativeCacheBytes = 1_500L * 1024 * 1024;

    /// <summary>Aggressive ceiling: 2,600 MiB (≈288 pictures at 2048×1152). Not the chosen setting.</summary>
    public const long AggressiveCacheBytes = 2_600L * 1024 * 1024;

    /// <summary>The size a picture occupies once decoded as RGBA8.</summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    public static int RgbaBytes(int width, int height) => checked(width * height * 4);

    /// <summary>Decides the decode size for one picture.</summary>
    /// <param name="width">The source width in pixels.</param>
    /// <param name="height">The source height in pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">A non-positive edge.</exception>
    public static ImagePlan Plan(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        long pixels = (long)width * height;
        double scale = 1.0;
        if (pixels > MaxDecodePixels) scale = Math.Sqrt(MaxDecodePixels / (double)pixels);

        int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        int targetHeight = Math.Max(1, (int)Math.Round(height * scale));

        int longest = Math.Max(targetWidth, targetHeight);
        if (longest > MaxLongEdge)
        {
            double edge = MaxLongEdge / (double)longest;
            scale *= edge;
            targetWidth = Math.Max(1, (int)Math.Round(targetWidth * edge));
            targetHeight = Math.Max(1, (int)Math.Round(targetHeight * edge));
        }

        return new ImagePlan(width, height, targetWidth, targetHeight, scale, RgbaBytes(targetWidth, targetHeight));
    }
}
