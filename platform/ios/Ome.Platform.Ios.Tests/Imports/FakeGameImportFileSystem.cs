using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests.Imports;

/// <summary>
/// An in-memory store for the import tests: files are sizes, not bytes, so a 5 GiB library costs nothing, and the copy
/// can be made to stop after a chosen number of bytes (the disk-full / cable-pull case) without touching a real disk.
/// </summary>
internal sealed class FakeGameImportFileSystem : IGameImportFileSystem
{
    private readonly Dictionary<string, long> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Free space reported to the planner; 10 GiB by default.</summary>
    public long FreeBytes { get; set; } = 10L * 1024 * 1024 * 1024;

    /// <summary>When set, the next copy throws <see cref="IOException"/> after this many bytes (a disk that fills up).</summary>
    public long? FailAfterBytes { get; set; }

    /// <summary>How many times a file copy was actually started (proves the resume skipped finished files).</summary>
    public int CopyCalls { get; private set; }

    /// <summary>The source paths that were copied, in order.</summary>
    public List<string> Copied { get; } = [];

    /// <summary>Chunk size used to simulate progress callbacks.</summary>
    public long ChunkBytes { get; set; } = 1024 * 1024;

    public FakeGameImportFileSystem AddDirectory(string path)
    {
        _directories.Add(Normalize(path));
        return this;
    }

    public FakeGameImportFileSystem AddFile(string path, long length)
    {
        string full = Normalize(path);
        _files[full] = length;
        string? directory = Path.GetDirectoryName(full);
        while (!string.IsNullOrEmpty(directory))
        {
            _directories.Add(directory);
            directory = Path.GetDirectoryName(directory);
        }

        return this;
    }

    public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

    public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

    public long FileLength(string path) => _files.TryGetValue(Normalize(path), out long length) ? length : 0;

    public IReadOnlyList<string> EnumerateFiles(string path)
    {
        string directory = Normalize(path);
        return _files.Keys
            .Where(file => string.Equals(Path.GetDirectoryName(file), directory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> EnumerateDirectories(string path)
    {
        string directory = Normalize(path);
        return _directories
            .Where(folder => string.Equals(Path.GetDirectoryName(folder), directory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public long GetAvailableFreeSpace(string path) => FreeBytes;

    public void CreateDirectory(string path)
    {
        _directories.Add(Normalize(path));
    }

    public void CopyFile(string source, string target, Action<long>? onBytes, CancellationToken cancellation)
    {
        CopyCalls++;
        Copied.Add(source);
        long length = FileLength(source);
        long budget = FailAfterBytes ?? long.MaxValue;
        long copied = 0;
        while (copied < length)
        {
            cancellation.ThrowIfCancellationRequested();
            long chunk = Math.Min(ChunkBytes, length - copied);
            if (copied + chunk > budget)
            {
                onBytes?.Invoke(budget - copied);
                throw new IOException("no space left on device (simulated)");
            }

            copied += chunk;
            onBytes?.Invoke(chunk);
        }

        AddFile(target, length);
    }

    public void DeleteDirectory(string path)
    {
        string directory = Normalize(path);
        foreach (string file in _files.Keys.Where(f => f.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _files.Remove(file);
        }

        foreach (string folder in _directories.Where(d => d.StartsWith(directory, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _directories.Remove(folder);
        }
    }

    public void MoveDirectory(string source, string target)
    {
        string from = Normalize(source);
        string to = Normalize(target);
        foreach (string file in _files.Keys.Where(f => f.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            long length = _files[file];
            _files.Remove(file);
            _files[to + Path.DirectorySeparatorChar + Path.GetFileName(file)] = length;
        }

        foreach (string folder in _directories.Where(d => d.StartsWith(from, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _directories.Remove(folder);
            _directories.Add(to + folder[from.Length..]);
        }

        _directories.Add(to);
    }

    /// <summary>Every file under a directory, as (name, length), for assertions.</summary>
    public IReadOnlyList<string> FilesUnder(string path)
    {
        string directory = Normalize(path);
        return _files.Keys
            .Where(file => file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
}
