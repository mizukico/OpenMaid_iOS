using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The fifth requirement of the profile work: the five behaviours the work asked for — arterial scales a 4 MP picture,
/// madou leaves it alone, an unknown identity falls back to arterial, an explicit profile overrides, and the picture cache
/// is unaffected by any of it.
/// </summary>
public sealed class ImageProfileTests
{
    private static byte[] Magic(string text)
    {
        byte[] bytes = new byte[32];
        System.Text.Encoding.ASCII.GetBytes(text, bytes);
        return bytes;
    }

    [Fact]
    public void ArterialScalesAFourMegapixelPicture()
    {
        // 2000×2000 is above arterial's 2,359,296 px threshold: sqrt(2,359,296/4,000,000) = 0.768 → 1536×1536.
        ImagePlan plan = ImageBudget.Plan(2000, 2000, ImageProfile.Arterial);

        Assert.True(plan.Downsampled);
        Assert.Equal(1536, plan.Width);
        Assert.Equal(1536, plan.Height);
        Assert.True(Math.Max(plan.Width, plan.Height) <= ImageProfile.Arterial.MaxLongEdge);
        Assert.True(plan.Width * plan.Height <= ImageProfile.Arterial.MaxPixels);
    }

    [Fact]
    public void MadouLeavesTheLargestShippedPictureAlone()
    {
        ImagePlan plan = ImageBudget.Plan(2000, 2000, ImageProfile.Madou);

        Assert.False(plan.Downsampled);
        Assert.Equal(1.0, plan.Scale);
        Assert.Equal(2000, plan.Width);
        Assert.Equal(2000, plan.Height);
        Assert.Equal(16_000_000, plan.RgbaBytes);
    }

    [Fact]
    public void AnUnidentifiedWorkFallsBackToArterial()
    {
        Assert.Same(ImageProfile.Arterial, ImageProfile.Default);
        Assert.Same(ImageProfile.Arterial, ImageProfile.ForSystemVersion(null));
        Assert.Same(ImageProfile.Arterial, ImageProfile.ForSystemVersion("SYS9999"));
        Assert.Same(ImageProfile.Arterial, ImageProfile.Detect(ReadOnlySpan<byte>.Empty));
        Assert.Same(ImageProfile.Arterial, ImageProfile.Detect(Magic("SYS9999 ")));

        // And the default path (no profile argument) scales the 4 MP picture.
        ImageBudget.DefaultProfile = ImageProfile.Arterial;
        Assert.True(ImageBudget.Plan(2000, 2000).Downsampled);
    }

    [Fact]
    public void TheIdentityChoosesTheProfile()
    {
        Assert.Same(ImageProfile.Arterial, ImageProfile.ForSystemVersion("SYS4438"));
        Assert.Same(ImageProfile.Madou, ImageProfile.ForSystemVersion("SYS4443"));
        // The magic as it sits at the head of SYSTEM4.BIN: "SYS4438 \x0b" and "SYS4443 ".
        byte[] arterialMagic = Magic("SYS4438 ");
        arterialMagic[8] = 0x0b;
        Assert.Same(ImageProfile.Arterial, ImageProfile.Detect(arterialMagic));
        Assert.Same(ImageProfile.Madou, ImageProfile.Detect(Magic("SYS4443 ")));
    }

    [Fact]
    public void AnExplicitProfileOverridesTheDefault()
    {
        ImageProfile previous = ImageBudget.DefaultProfile;
        try
        {
            ImageBudget.DefaultProfile = ImageProfile.Madou;
            Assert.False(ImageBudget.Plan(2000, 2000).Downsampled);              // the default now allows it
            Assert.True(ImageBudget.Plan(2000, 2000, ImageProfile.Arterial).Downsampled);  // the argument still wins

            ImageBudget.DefaultProfile = ImageProfile.Arterial;
            Assert.True(ImageBudget.Plan(2000, 2000).Downsampled);
            Assert.False(ImageBudget.Plan(2000, 2000, ImageProfile.Madou).Downsampled);
        }
        finally
        {
            ImageBudget.DefaultProfile = previous;
        }
    }

    [Fact]
    public void ThePictureCacheIsUnaffectedByTheProfile()
    {
        // The profile only moves the decode size; the byte ceiling and the LRU stay where they were.
        Assert.Equal(1_572_864_000, ImageBudget.ConservativeCacheBytes);
        var cache = new ImageCache<string>(ImageBudget.ConservativeCacheBytes);
        int madouBytes = ImageBudget.Plan(2000, 2000, ImageProfile.Madou).RgbaBytes;

        Assert.True(cache.TryAdd("AE830AA.AGF", madouBytes));
        Assert.Equal(madouBytes, cache.CurrentBytes);
        Assert.Equal(ImageBudget.ConservativeCacheBytes, cache.BudgetBytes);
        Assert.Equal(0, cache.Evictions);
    }

    [Fact]
    public void TheDocumentedConstantsAreTheOnesTheWorkSpecified()
    {
        Assert.Equal(("arterial", 2_359_296, 2048), (ImageProfile.Arterial.Name, ImageProfile.Arterial.MaxPixels, ImageProfile.Arterial.MaxLongEdge));
        Assert.Equal(("madou", 4_000_000, 2080), (ImageProfile.Madou.Name, ImageProfile.Madou.MaxPixels, ImageProfile.Madou.MaxLongEdge));
        Assert.Equal(ImageBudget.MaxDecodePixels, ImageProfile.Arterial.MaxPixels);
        Assert.Equal(ImageBudget.MaxLongEdge, ImageProfile.Arterial.MaxLongEdge);
    }

    [Fact]
    public void ANonPositiveProfileLimitIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => ImageBudget.Plan(100, 100, new ImageProfile("bad", 0, 2048)));
        Assert.Throws<ArgumentNullException>(() => ImageBudget.Plan(100, 100, new ImageProfile("bad", 1000, 0)));
    }
}
