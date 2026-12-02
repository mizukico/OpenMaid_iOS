namespace Ome.Platform.Ios.Tests;

public sealed class IosPlatformTests
{
    [Fact]
    public void Start_CreatesTheSandboxAndRecordsTheLaunch()
    {
        using var container = new TestContainer();
        IosPlatform platform = IosPlatform.Create(container.Environment);

        IReadOnlyList<string> created = platform.Start();

        Assert.Equal(Enum.GetValues<SandboxFolder>().Length, created.Count);
        foreach (SandboxFolder folder in Enum.GetValues<SandboxFolder>())
            Assert.True(Directory.Exists(platform.Layout.Folder(folder)), folder.ToString());
        Assert.Equal(AppActivationState.Foreground, platform.Activation.State);

        platform.Log.Close();
        string log = File.ReadAllText(platform.Log.FilePath);
        Assert.Contains("OpenMaid iOS platform layer starting", log, StringComparison.Ordinal);
        Assert.Contains(platform.Layout.Root, log, StringComparison.Ordinal);
        foreach (SandboxFolder folder in Enum.GetValues<SandboxFolder>())
            Assert.Contains(platform.Layout.Folder(folder), log, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_IsRepeatable()
    {
        using var container = new TestContainer();
        IosPlatform first = IosPlatform.Create(container.Environment);
        first.Start();
        first.Log.Close();

        IosPlatform second = IosPlatform.Create(container.Environment);
        Assert.Empty(second.Start());
        second.Log.Close();
    }

    [Fact]
    public void Create_TakesTheContainerItIsGivenAndTheContainerOfTheProcess()
    {
        using var container = new TestContainer();
        IosPlatform explicitContainer = IosPlatform.Create(container.Environment);
        Assert.Equal(container.Home, explicitContainer.Layout.Environment.HomeDirectory);

        // The process environment is the device's own: HOME names the container iOS gave the app.
        IosPlatform process = IosPlatform.Create();
        Assert.True(Path.IsPathRooted(process.Layout.Environment.HomeDirectory));
        Assert.True(process.Layout.IsWellFormed(out string reason), reason);
    }

    [Fact]
    public void Platform_ResolvesFilesWhoseCaseDiffers()
    {
        using var container = new TestContainer();
        IosPlatform platform = IosPlatform.Create(container.Environment);
        platform.Start();
        container.Write(Path.Combine(platform.Layout.GamePath("arterial"), "sys4ini.bin"), "catalog");

        Assert.NotNull(platform.Names.Find(platform.Layout.GamePath("arterial"), "SYS4INI.BIN"));
        Assert.Equal(platform.Layout.GamePath("arterial"),
                     IosLaunchPlan.RequireGameRoot(platform.Layout, "arterial", platform.Names));
        platform.Log.Close();
    }
}
