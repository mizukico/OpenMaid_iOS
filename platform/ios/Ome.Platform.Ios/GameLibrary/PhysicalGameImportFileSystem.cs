using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Ome.Platform.Ios;

/// <summary>
/// The real file operations: read-only copies of the user's folder into the app's sandbox, with a 1 MiB chunk so the
/// screen can show progress (and the phone can cancel) while several gigabytes move.
/// </summary>
/// <remarks>
/// Nothing here writes to the source: it is opened <see cref="FileMode.Open"/> + <see cref="FileAccess.Read"/> and
/// streamed into the staging folder under <c>Documents/Games</c>. The atomic step is <see cref="MoveDirectory"/>
/// (<c>Directory.Move</c>, a rename inside the sandbox volume).
/// </remarks>
public sealed class PhysicalGameImportFileSystem : IGameImportFileSystem
{
    /// <summary>Copy chunk: 1 MiB balances syscall count against progress granularity.</summary>
    public const int ChunkBytes = 1024 * 1024;

    /// <inheritdoc />
    public bool DirectoryExists(string path) => Directory.Exists(path);

    /// <inheritdoc />
    public bool FileExists(string path) => File.Exists(path);

    /// <inheritdoc />
    public long FileLength(string path) => new FileInfo(path).Length;

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateFiles(string path) => Directory.GetFiles(path);

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateDirectories(string path) => Directory.GetDirectories(path);

    /// <inheritdoc />
    public long GetAvailableFreeSpace(string path)
    {
        // The path may not exist yet (Documents/Games on a first import): walk up to the nearest ancestor that does.
        string probe = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
        {
            probe = Path.GetDirectoryName(probe) ?? string.Empty;
        }

        if (string.IsNullOrEmpty(probe))
        {
            probe = Path.GetPathRoot(Path.GetFullPath(path)) ?? "/";
        }

        return new DriveInfo(Path.GetPathRoot(probe) ?? "/").AvailableFreeSpace;
    }

    /// <inheritdoc />
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    /// <inheritdoc />
    public void CopyFile(string source, string target, Action<long>? onBytes, CancellationToken cancellation)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkBytes,
            FileOptions.SequentialScan);
        using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, ChunkBytes);
        byte[] buffer = new byte[ChunkBytes];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
            onBytes?.Invoke(read);
        }
    }

    /// <inheritdoc />
    public void DeleteDirectory(string path) => Directory.Delete(path, recursive: true);

    /// <inheritdoc />
    public void MoveDirectory(string source, string target) => Directory.Move(source, target);
}
