using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The picture budget's hard numbers: nothing at or below the library's largest picture is scaled, anything larger is
/// scaled by the documented formula and capped at a 2048 long edge, and the cache ceiling is bytes.
/// </summary>
public sealed class ImageBudgetTests
{
    [Theory]
    [InlineData(1024, 576)]   // the typical scene picture
    [InlineData(2048, 1152)]  // the library's largest: exactly the threshold
    [InlineData(1920, 1080)]
    public void APictureAtOrBelowTheThresholdIsNotScaled(int width, int height)
    {
        ImagePlan plan = ImageBudget.Plan(width, height);

        Assert.False(plan.Downsampled);
        Assert.Equal(1.0, plan.Scale);
        Assert.Equal(width, plan.Width);
        Assert.Equal(height, plan.Height);
        Assert.Equal(ImageBudget.RgbaBytes(width, height), plan.RgbaBytes);
    }

    [Fact]
    public void TheThresholdIsTheLargestPictureInTheLibrary()
    {
        Assert.Equal(2048 * 1152, ImageBudget.MaxDecodePixels);
        Assert.Equal(9_437_184, ImageBudget.RgbaBytes(2048, 1152));   // 9 MiB
    }

    [Fact]
    public void ALargerPictureIsScaledByTheDocumentedFormula()
    {
        // 4096×2160 = 8,847,360 px: sqrt(2,359,296 / 8,847,360) = 0.5164, then the 2048 long edge caps it at 0.5.
        ImagePlan plan = ImageBudget.Plan(4096, 2160);

        Assert.True(plan.Downsampled);
        Assert.Equal(2048, plan.Width);
        Assert.Equal(1080, plan.Height);
        Assert.True(plan.RgbaBytes <= ImageBudget.RgbaBytes(2048, 1080));
        Assert.InRange(plan.Scale, 0.49, 0.52);
    }

    [Fact]
    public void TheLongEdgeNeverExceeds2048()
    {
        ImagePlan plan = ImageBudget.Plan(10_000, 1_000);

        Assert.True(Math.Max(plan.Width, plan.Height) <= ImageBudget.MaxLongEdge);
        Assert.True(plan.Width * plan.Height <= ImageBudget.MaxDecodePixels);
    }

    [Fact]
    public void TheConservativeCeilingIsOneThousandFiveHundredMebibytes()
    {
        Assert.Equal(1_572_864_000, ImageBudget.ConservativeCacheBytes);
        // The document's counts: 666 pictures at 1024×576, 166 at 2048×1152.
        Assert.Equal(666, (int)(ImageBudget.ConservativeCacheBytes / ImageBudget.RgbaBytes(1024, 576)));
        Assert.Equal(166, (int)(ImageBudget.ConservativeCacheBytes / ImageBudget.RgbaBytes(2048, 1152)));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-1, 10)]
    public void ANonPositiveEdgeIsRefused(int width, int height)
        => Assert.Throws<ArgumentOutOfRangeException>(() => ImageBudget.Plan(width, height));
}
