namespace Ome.Engine.Ios.Tests;

/// <summary>
/// The layer question has to travel through every store, not be guessed with an <c>is</c> test: on the device
/// <c>store=CatalogTrackingAssetStore</c> made <c>_store is Sys4AssetStore</c> false for every script, so the loose Chinese
/// stayed CP932 and every script reported <c>layer=archive</c> (W253). These read the two sources that implement the seam —
/// the real classes drag the whole catalog in, so the assertion is on the wiring that failed.
/// </summary>
public sealed class Sys4StoreLayerTests
{
    private static string RepoRoot()
    {
        string directory = AppContext.BaseDirectory;
        for (int up = 0; up < 6; up++)
        {
            string candidate = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, ".."));
            if (Directory.Exists(System.IO.Path.Combine(candidate, "upstream", "engine"))) return candidate;
            directory = candidate;
        }

        throw new DirectoryNotFoundException("repository root not found from " + AppContext.BaseDirectory);
    }

    private static string Read(string relative) =>
        File.ReadAllText(System.IO.Path.Combine(RepoRoot(), relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));

    [Fact]
    public void TheStoreInterfaceAsksEveryImplementationForTheLayer()
    {
        string store = Read("upstream/engine/Ome.Engine/Sys4/Sys4AssetStore.cs");

        Assert.Contains("bool IsLoose(AssetEntry entry)", store);
        // The decorator forwards; a decorator that answered on its own would hide the wrapped store's answer.
        Assert.Contains("public bool IsLoose(AssetEntry entry) => _inner.IsLoose(entry);", store);
        // The real store answers from the location decision it already makes.
        Assert.Contains("public bool IsLoose(AssetEntry entry) => Locate(entry).Loose;", store);
    }

    [Fact]
    public void TheProviderAsksTheStoreInsteadOfGuessingWithIs()
    {
        string provider = Read("upstream/engine/Ome.Engine/Sys4/Sys4ScriptProvider.cs");

        Assert.Contains("_store.IsLoose(entry)", provider);
        Assert.DoesNotContain("is Sys4AssetStore", provider);
        // The hook's byte count is the payload's length, not a constant.
        Assert.Contains("payload.Length", provider);
    }
}
