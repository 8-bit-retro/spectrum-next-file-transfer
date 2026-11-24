using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>
/// Uniform view of a machine's file system. Paths are "X:" + separator + segments; the empty string means
/// "the list of drives". All failures surface as <see cref="ProtocolException"/> with an <see cref="ErrorCode"/>.
/// </summary>
public interface IFileSystem
{
    Side Side { get; }
    string DisplayName { get; }
    char Separator { get; }
    bool IsAvailable { get; }

    Task<IReadOnlyList<DriveRecord>> GetDrivesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DirEntry>> ListAsync(string path, CancellationToken ct = default);
    Task<DirEntry?> StatAsync(string path, CancellationToken ct = default);
    Task CreateDirectoryAsync(string path, CancellationToken ct = default);
    Task DeleteFileAsync(string path, CancellationToken ct = default);
    Task DeleteDirectoryAsync(string path, CancellationToken ct = default);
    Task RenameAsync(string from, string to, CancellationToken ct = default);
    Task<IFileReader> OpenReadAsync(string path, CancellationToken ct = default);
    Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, CancellationToken ct = default);

    /// <summary>Maximum single file size the destination can hold.</summary>
    long MaxFileSize { get; }

    /// <summary>Makes a leaf name valid for this file system.</summary>
    string SanitiseName(string name);
}

/// <summary>A file system that can compute the CRC-32 (IEEE) of a stored file itself (used by the verify option).</summary>
public interface IChecksumFileSystem : IFileSystem
{
    Task<uint> Crc32Async(string path, CancellationToken ct = default);
}

/// <summary>
/// A file system reached over a link that can drop (the Next). When <see cref="CanResume"/>, a copy interrupted by a
/// link loss can reopen its file at an offset on the next connection instead of starting again (phase 6f).
/// </summary>
public interface IResumableFileSystem : IFileSystem
{
    bool CanResume { get; }

    Task<IFileReader> OpenReadAsync(string path, long offset, CancellationToken ct = default);

    /// <param name="resumeAt">Null: create (or truncate) the file, keeping the partial file if the link drops.
    /// Otherwise continue the kept partial file from this offset.</param>
    Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, long? resumeAt, CancellationToken ct = default);
}

public interface IFileReader : IAsyncDisposable
{
    long Size { get; }
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default);
}

public interface IFileWriter : IAsyncDisposable
{
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);
    Task AbortAsync();
}

public readonly record struct Breadcrumb(string Label, string Path);

/// <summary>Path arithmetic shared by both sides; only the separator differs.</summary>
public static class PathUtil
{
    public static string Root(char drive, char sep) => $"{char.ToUpperInvariant(drive)}:{sep}";

    public static bool IsRoot(string path) => path.Length == 3 && path[1] == ':';

    public static string Normalise(string path, char sep)
    {
        if (string.IsNullOrEmpty(path))
            return string.Empty;
        path = path.Replace(sep == '/' ? '\\' : '/', sep);
        if (path.Length == 2 && path[1] == ':')
            return path + sep;
        return path.Length > 3 && path[^1] == sep ? path.TrimEnd(sep) : path;
    }

    public static string Combine(string dir, string name, char sep) =>
        dir.Length > 0 && dir[^1] == sep ? dir + name : dir + sep + name;

    /// <summary>Parent directory; a drive root's parent is "" (the drive list); "" has no parent.</summary>
    public static string? GetParent(string path, char sep)
    {
        if (path.Length == 0)
            return null;
        if (IsRoot(path))
            return string.Empty;
        var idx = path.LastIndexOf(sep);
        return idx <= 2 ? path[..3] : path[..idx];
    }

    public static string GetName(string path, char sep)
    {
        if (IsRoot(path))
            return path[..2];
        var idx = path.LastIndexOf(sep);
        return idx < 0 ? path : path[(idx + 1)..];
    }

    public static IReadOnlyList<Breadcrumb> Breadcrumbs(string path, string rootLabel, char sep)
    {
        var crumbs = new List<Breadcrumb> { new(rootLabel, string.Empty) };
        if (path.Length == 0)
            return crumbs;
        var root = path[..3];
        crumbs.Add(new Breadcrumb(path[..2], root));
        var current = root;
        foreach (var part in path[3..].Split(sep, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Combine(current, part, sep);
            crumbs.Add(new Breadcrumb(part, current));
        }
        return crumbs;
    }

    /// <summary>True when <paramref name="candidate"/> equals or lies beneath <paramref name="ancestor"/>.</summary>
    public static bool IsSameOrBeneath(string candidate, string ancestor, char sep)
    {
        if (candidate.Equals(ancestor, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = ancestor[^1] == sep ? ancestor : ancestor + sep;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool SameDrive(string a, string b) =>
        a.Length >= 2 && b.Length >= 2 && char.ToUpperInvariant(a[0]) == char.ToUpperInvariant(b[0]);
}
