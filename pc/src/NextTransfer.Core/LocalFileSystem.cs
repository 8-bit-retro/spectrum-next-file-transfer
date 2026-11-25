using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>The PC's own file system. Writes go to a ".nxft-part" file that is renamed into place on commit.</summary>
public sealed class LocalFileSystem : IChecksumFileSystem
{
    private const string PartSuffix = ".nxft-part";
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public Side Side => Side.Pc;
    public string DisplayName => Environment.MachineName;
    public char Separator => '\\';
    public bool IsAvailable => true;
    public long MaxFileSize => long.MaxValue;

    /// <summary>How long a drive may take to answer before it is left out of the list. A disconnected network
    /// mapping can take ~20 s to report "not ready", longer than the Next waits for an upcall reply (10 s).</summary>
    public static TimeSpan DriveProbeTimeout { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Lists the ready drives. Each drive is probed in parallel; one that has not answered within
    /// <see cref="DriveProbeTimeout"/> is treated as not ready (its probe finishes in the background).</summary>
    public async Task<IReadOnlyList<DriveRecord>> GetDrivesAsync(CancellationToken ct = default)
    {
        var probes = DriveInfo.GetDrives().Select(d => Task.Run(() => Probe(d), ct)).ToList();
        try
        {
            await Task.WhenAll(probes).WaitAsync(DriveProbeTimeout, ct);
        }
        catch (TimeoutException)
        {
            // Slow drives are left out below.
        }
        return probes.Where(p => p.IsCompletedSuccessfully && p.Result is not null).Select(p => p.Result!).ToList();
    }

    private static DriveRecord? Probe(DriveInfo d)
    {
        try
        {
            if (!d.IsReady)
                return null;
            var flags = d.DriveType switch
            {
                DriveType.Removable => DriveFlags.Removable,
                DriveType.CDRom => DriveFlags.Removable | DriveFlags.ReadOnly,
                DriveType.Ram => DriveFlags.RamDrive,
                _ => DriveFlags.None,
            };
            string label;
            try { label = d.VolumeLabel; } catch (IOException) { label = string.Empty; }
            return new DriveRecord(d.Name[0], flags, ToKiB(d.TotalSize), ToKiB(d.AvailableFreeSpace), label);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;   // went away or became unreadable between IsReady and the size queries
        }
    }

    private static uint ToKiB(long bytes) => (uint)Math.Min(bytes / 1024, uint.MaxValue);

    public Task<IReadOnlyList<DirEntry>> ListAsync(string path, CancellationToken ct = default) => Guard(() =>
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
            throw new ProtocolException(ErrorCode.NotFound, $"Folder not found: {path}");
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var list = new List<DirEntry>();
        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (info.Name.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(ToEntry(info));
        }
        return (IReadOnlyList<DirEntry>)list;
    }, ct);

    public Task<DirEntry?> StatAsync(string path, CancellationToken ct = default) => Guard(() =>
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.Exists ? ToEntry(info) : null;
    }, ct);

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Guard(() =>
    {
        if (File.Exists(path))
            throw new ProtocolException(ErrorCode.Exists, $"A file with that name exists: {path}");
        Directory.CreateDirectory(path);
        return true;
    }, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct = default) => Guard(() =>
    {
        if (!File.Exists(path))
            throw new ProtocolException(ErrorCode.NotFound, $"File not found: {path}");
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
        return true;
    }, ct);

    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) => Guard(() =>
    {
        if (!Directory.Exists(path))
            throw new ProtocolException(ErrorCode.NotFound, $"Folder not found: {path}");
        if (Directory.EnumerateFileSystemEntries(path).Any())
            throw new ProtocolException(ErrorCode.NotEmpty, $"Folder not empty: {path}");
        Directory.Delete(path);
        return true;
    }, ct);

    public Task RenameAsync(string from, string to, CancellationToken ct = default) => Guard(() =>
    {
        if (File.Exists(to) || Directory.Exists(to))
            throw new ProtocolException(ErrorCode.Exists, $"Already exists: {to}");
        if (Directory.Exists(from))
            Directory.Move(from, to);
        else
            File.Move(from, to);
        return true;
    }, ct);

    public Task<IFileReader> OpenReadAsync(string path, CancellationToken ct = default) => Guard<IFileReader>(() =>
        new Reader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true)), ct);

    public Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, CancellationToken ct = default) => Guard<IFileWriter>(() =>
    {
        var part = path + PartSuffix;
        var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        if (size > 0)
            stream.SetLength(size);
        return new Writer(stream, part, path, modified);
    }, ct);

    public Task<uint> Crc32Async(string path, CancellationToken ct = default) => Guard(() =>
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var crc = new Crc32();
        var buffer = new byte[1 << 16];
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            crc.Append(buffer.AsSpan(0, n));
        }
        return crc.Value;
    }, ct);

    public string SanitiseName(string name)
    {
        var chars = name.Select(c => Array.IndexOf(InvalidNameChars, c) >= 0 ? '_' : c).ToArray();
        var result = new string(chars).TrimEnd(' ', '.');
        return result.Length == 0 ? "_" : result;
    }

    private static DirEntry ToEntry(FileSystemInfo info)
    {
        var attr = FatAttributes.None;
        if (info.Attributes.HasFlag(FileAttributes.Directory)) attr |= FatAttributes.Directory;
        if (info.Attributes.HasFlag(FileAttributes.ReadOnly)) attr |= FatAttributes.ReadOnly;
        if (info.Attributes.HasFlag(FileAttributes.Hidden)) attr |= FatAttributes.Hidden;
        if (info.Attributes.HasFlag(FileAttributes.System)) attr |= FatAttributes.System;
        if (info.Attributes.HasFlag(FileAttributes.Archive)) attr |= FatAttributes.Archive;
        var size = info is FileInfo f ? f.Length : 0;
        return new DirEntry(info.Name, attr, size, info.LastWriteTime);
    }

    private static Task<T> Guard<T>(Func<T> action, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (MapException(ex) is { } mapped)
        {
            throw mapped;
        }
    }, ct);

    internal static ProtocolException? MapException(Exception ex) => ex switch
    {
        ProtocolException => null,
        FileNotFoundException or DirectoryNotFoundException => new ProtocolException(ErrorCode.NotFound, ex.Message),
        UnauthorizedAccessException => new ProtocolException(ErrorCode.AccessDenied, ex.Message),
        PathTooLongException or ArgumentException or NotSupportedException => new ProtocolException(ErrorCode.BadPath, ex.Message),
        IOException io when io.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) => new ProtocolException(ErrorCode.DiskFull, ex.Message),
        IOException io when io.HResult is unchecked((int)0x80070050) or unchecked((int)0x800700B7) => new ProtocolException(ErrorCode.Exists, ex.Message),
        IOException => new ProtocolException(ErrorCode.Io, ex.Message),
        _ => null,
    };

    private sealed class Reader(FileStream stream) : IFileReader
    {
        public long Size => stream.Length;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            try
            {
                return await stream.ReadAsync(buffer, ct);
            }
            catch (Exception ex) when (MapException(ex) is { } mapped)
            {
                throw mapped;
            }
        }

        public ValueTask DisposeAsync() => stream.DisposeAsync();
    }

    private sealed class Writer(FileStream stream, string partPath, string finalPath, DateTime? modified) : IFileWriter
    {
        private bool _done;

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            try
            {
                await stream.WriteAsync(data, ct);
            }
            catch (Exception ex) when (MapException(ex) is { } mapped)
            {
                throw mapped;
            }
        }

        public async Task CommitAsync(CancellationToken ct = default)
        {
            try
            {
                stream.SetLength(stream.Position);
                await stream.FlushAsync(ct);
                await stream.DisposeAsync();
                if (File.Exists(finalPath))
                {
                    File.SetAttributes(finalPath, FileAttributes.Normal);
                    File.Delete(finalPath);
                }
                File.Move(partPath, finalPath);
                if (modified is { } m)
                    File.SetLastWriteTime(finalPath, m);
                _done = true;
            }
            catch (Exception ex) when (MapException(ex) is { } mapped)
            {
                throw mapped;
            }
        }

        public async Task AbortAsync()
        {
            if (_done)
                return;
            _done = true;
            await stream.DisposeAsync();
            try { File.Delete(partPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public async ValueTask DisposeAsync() => await AbortAsync();
    }
}
