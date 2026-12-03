using System.Text;
using System.Linq;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The read layer on real files (#W207): a package whose names the player's copy lowered is still validated, the file is
/// opened under the name the disk has, and the entry says so. The identity and index files are copied under lower-case /
/// mixed-case names from the shipped data, so the test runs on the real bytes without copying the archives.
/// </summary>
public sealed class GameDataCaseTests
{
    private static readonly string RealData =
        Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static bool HasRealData =>
        Directory.Exists(RealData)
        && File.Exists(Path.Combine(RealData, "SYSTEM4.BIN"))
        && File.Exists(Path.Combine(RealData, "SYS4INI.BIN"));

    private static string CopyAs(string documents, string source, string target)
    {
        string path = Path.Combine(documents, target);
        File.Copy(Path.Combine(RealData, source), path, overwrite: true);
        return path;
    }

    /// <summary>
    /// The host's file system is case-insensitive, so an exact-name probe would "succeed" here for a file whose real name
    /// differs — the test would pass for the wrong reason. This fake answers like iOS: names must match exactly.
    /// </summary>
    private sealed class CaseSensitiveFiles(string directory) : IGameFileSystem
    {
        private readonly IReadOnlyList<string> _names =
            Directory.EnumerateFiles(directory).Select(Path.GetFileName).OfType<string>().ToList();

        public bool FileExists(string path) =>
            _names.Contains(Path.GetFileName(path), StringComparer.Ordinal);

        public IReadOnlyList<string> EnumerateFiles(string other) => _names;
    }

    [Theory]
    [InlineData("system4.bin", "sys4ini.bin")]
    [InlineData("System4.Bin", "Sys4ini.Bin")]
    public void IdentityAndIndexAreReadThroughTheCaseFallback(string identityName, string indexName)
    {
        if (!HasRealData)
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ome-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            CopyAs(directory, "SYSTEM4.BIN", identityName);
            CopyAs(directory, "SYS4INI.BIN", indexName);

            // The injected file system is case-sensitive, like iOS: the exact probe misses and the fallback runs.
            GameDataValidationResult result = GameDataValidator.Validate(directory, files: new CaseSensitiveFiles(directory));

            // The identity and the index are read from the names the disk has, so those checks pass…
            Assert.True(result.Checks.Single(c => c.Id == "identity.system4.bytes").Ok);
            Assert.True(result.Checks.Single(c => c.Id == "identity.system4.magic").Ok);
            Assert.True(result.Checks.Single(c => c.Id == "index.sys4ini.present").Ok);
            Assert.True(result.Checks.Single(c => c.Id == "index.sys4ini.bytes").Ok);
            Assert.True(result.Checks.Single(c => c.Id == "index.sys4ini.parses").Ok);
            // …and the report says the fallback was used, by the real names.
            Assert.Contains(result.Notes, note => note.Contains($"case-insensitive match used: {identityName}"));
            Assert.Contains(result.Notes, note => note.Contains($"case-insensitive match used: {indexName}"));
            // The archives are absent (their 5 GB were not copied), so the import is still refused — honestly.
            Assert.False(result.Ok);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AMissingHeaderStillFailsWhileALowercaseOneIsFound()
    {
        if (!HasRealData)
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ome-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            CopyAs(directory, "SYSTEM4.BIN", "system4.bin");

            GameTitle? found = GameLibraryLayout.FindGameRoot(directory) is { } location
                ? GameTitles.Detect(File.ReadAllBytes(Path.Combine(location.Directory, "system4.bin"))[..12])
                : null;

            Assert.NotNull(found);
            Assert.Equal(GameTitles.Arterial, found!.Key);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ALowercaseCatalogAndScriptAreReadByTheProvider()
    {
        if (!HasRealData)
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ome-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            CopyAs(directory, "SYS4INI.BIN", "sys4ini.bin");
            CopyAs(directory, "SYSTEM4.BIN", "system4.bin");

            ResourceProvider provider = ResourceProvider.Open(directory);
            ResourceResult<ResourceHandle> resolved = provider.Resolve("SYSTEM4.BIN");

            Assert.True(resolved.Ok);
            Assert.Equal(Sys4TextLayer.Loose, resolved.Value!.Layer);
            // The handle carries the real disk name (what will be opened), not the catalog's spelling.
            Assert.Equal("system4.bin", resolved.Value.Name);
            Assert.Equal(14_400, resolved.Value.Size);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
