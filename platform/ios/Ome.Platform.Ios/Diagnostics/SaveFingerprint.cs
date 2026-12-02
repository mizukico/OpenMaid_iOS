using System.Globalization;
using System.Security.Cryptography;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// A save file as the package may describe it: its name, its size and its hash. Never its content.
/// </summary>
/// <remarks>
/// A save is the user's own progress and can be large; the contract (`§6`) allows only hashes, and a hash answers the
/// question we actually have — "is this the same save as the one in my copy?" — without carrying anyone's data out of
/// their device.
/// </remarks>
/// <param name="Name">The file's name as the game wrote it.</param>
/// <param name="Bytes">Its size.</param>
/// <param name="Sha256">Its hash, lowercase hex.</param>
public sealed record SaveFingerprint(string Name, long Bytes, string Sha256)
{
    /// <summary>
    /// The saves under <paramref name="directories"/>, hashed in a stream so a large file never sits in memory.
    /// </summary>
    /// <param name="directories">Folders to look in; missing ones are skipped.</param>
    /// <param name="maxFiles">The most files fingerprinted, so a pathological folder cannot stall a report.</param>
    public static IReadOnlyList<SaveFingerprint> Collect(IEnumerable<string> directories, int maxFiles = 200)
    {
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFiles, 1);
        var fingerprints = new List<SaveFingerprint>();
        foreach (string directory in directories)
        {
            if (fingerprints.Count >= maxFiles) break;
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) continue;
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string file in files)
            {
                if (fingerprints.Count >= maxFiles) break;
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                                      64 * 1024, FileOptions.SequentialScan);
                    byte[] hash = SHA256.HashData(stream);
                    fingerprints.Add(new SaveFingerprint(
                        Path.GetFileName(file), stream.Length, Convert.ToHexStringLower(hash)));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A save that cannot be read is simply absent from the list; the game's own error says why.
                }
            }
        }
        return fingerprints;
    }

    /// <summary>The hash as the game stores sizes elsewhere: stable across runs and platforms.</summary>
    public string Describe() => $"{Name} {Bytes.ToString(CultureInfo.InvariantCulture)} {Sha256}";
}
