using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>The Next's file system, accessed over a <see cref="NextLink"/>.</summary>
public sealed class NextFileSystem(NextLink link, string displayName, bool canResume = false) : IResumableFileSystem, IChecksumFileSystem
{
    private static readonly TimeSpan SlowOperation = TimeSpan.FromSeconds(10);
    private const string IllegalFatChars = "\\/:*?\"<>|";

    public NextLink Link => link;
    public Side Side => Side.Next;
    public string DisplayName => displayName;
    public char Separator => '/';
    public bool IsAvailable => !link.IsFaulted;
    public long MaxFileSize => uint.MaxValue;
    public bool CanResume => canResume;

    public async Task<IReadOnlyList<DriveRecord>> GetDrivesAsync(CancellationToken ct = default)
    {
        var reply = await link.RequestAsync(MessageType.Drives, ReadOnlyMemory<byte>.Empty, ct, SlowOperation);
        return Messages.DecodeDrives(reply.Payload.Span);
    }

    public async Task<IReadOnlyList<DirEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var all = new List<DirEntry>();
        while (true)
        {
            var reply = await link.RequestAsync(MessageType.List, Messages.EncodeListRequest((ushort)all.Count, path), ct, SlowOperation);
            var page = Messages.DecodeListPage(reply.Payload.Span);
            all.AddRange(page.Entries);
            if (!page.More || page.Entries.Count == 0)
                return all;
        }
    }

    public async Task<DirEntry?> StatAsync(string path, CancellationToken ct = default)
    {
        try
        {
            var reply = await link.RequestAsync(MessageType.Stat, Messages.EncodePath(path), ct);
            return Messages.DecodeEntry(reply.Payload.Span);
        }
        catch (ProtocolException ex) when (ex.Code == ErrorCode.NotFound)
        {
            return null;
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        link.RequestAsync(MessageType.MkDir, Messages.EncodePath(path), ct, SlowOperation);

    public Task DeleteFileAsync(string path, CancellationToken ct = default) =>
        link.RequestAsync(MessageType.Delete, Messages.EncodePath(path), ct, SlowOperation);

    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) =>
        link.RequestAsync(MessageType.RmDir, Messages.EncodePath(path), ct, SlowOperation);

    public Task RenameAsync(string from, string to, CancellationToken ct = default)
    {
        if (!PathUtil.SameDrive(from, to))
            throw new ProtocolException(ErrorCode.Unsupported, "Rename across drives is not supported.");
        return link.RequestAsync(MessageType.Rename, Messages.EncodeRename(from, to), ct, SlowOperation);
    }

    public async Task<uint> Crc32Async(string path, CancellationToken ct = default)
    {
        var reply = await link.RequestAsync(MessageType.Crc32, Messages.EncodePath(path), ct, TimeSpan.FromMinutes(5));
        return Messages.DecodeU32(reply.Payload.Span);
    }

    public Task<IFileReader> OpenReadAsync(string path, CancellationToken ct = default) => OpenReadAsync(path, 0, ct);

    public async Task<IFileReader> OpenReadAsync(string path, long offset, CancellationToken ct = default)
    {
        if (offset != 0 && !canResume)
            throw new ProtocolException(ErrorCode.Unsupported, "This NXFT cannot resume a read.");
        // The offset goes only to a Next that understands it: an older one would ignore it and read from 0.
        var reply = await link.RequestAsync(MessageType.OpenRead, Messages.EncodeOpenRead(path, offset != 0 ? (uint)offset : null), ct, SlowOperation);
        var (handle, size) = Messages.DecodeOpenReadResponse(reply.Payload.Span);
        return new Reader(link, handle, size);
    }

    public Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, CancellationToken ct = default) =>
        OpenWriteAsync(path, size, modified, null, ct);

    public async Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, long? resumeAt, CancellationToken ct = default)
    {
        if (size > MaxFileSize)
            throw new ProtocolException(ErrorCode.Unsupported, "Files of 4 GB or more cannot be stored on a FAT32 card.");
        if (resumeAt is not null && !canResume)
            throw new ProtocolException(ErrorCode.Unsupported, "This NXFT cannot resume a write.");
        var flags = !canResume ? OpenWriteFlags.None
            : resumeAt is null ? OpenWriteFlags.Resumable
            : OpenWriteFlags.Resumable | OpenWriteFlags.Resume;
        var request = new OpenWriteRequest((uint)size, modified, path, flags, (uint)(resumeAt ?? 0));
        var reply = await link.RequestAsync(MessageType.OpenWrite, Messages.EncodeOpenWrite(request), ct, SlowOperation);
        return new Writer(link, Messages.DecodeU8(reply.Payload.Span));
    }

    public string SanitiseName(string name)
    {
        var chars = name.Select(c => c < 0x20 || c > 0xFF || IllegalFatChars.Contains(c) ? '_' : c).ToArray();
        var result = new string(chars).TrimEnd(' ', '.');
        return result.Length == 0 ? "_" : result;
    }

    private sealed class Reader(NextLink link, byte handle, uint size) : IFileReader
    {
        private bool _closed;

        public long Size => size;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var length = (ushort)Math.Min(buffer.Length, link.ChunkSize);
            var reply = await link.RequestAsync(MessageType.Read, Messages.EncodeRead(handle, length, link.ReadReplyDelay), ct, SlowOperation);
            reply.Payload.CopyTo(buffer);
            return reply.Payload.Length;
        }

        public async ValueTask DisposeAsync()
        {
            if (_closed || link.IsFaulted)
                return;
            _closed = true;
            try { await link.RequestAsync(MessageType.Close, Messages.EncodeClose(handle, CloseMode.Commit)); }
            catch (Exception ex) when (ex is ProtocolException or LinkException) { }
        }
    }

    private sealed class Writer(NextLink link, byte handle) : IFileWriter
    {
        private bool _closed;

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            while (!data.IsEmpty)
            {
                var chunk = data[..Math.Min(data.Length, link.ChunkSize)];
                var reply = await link.RequestAsync(MessageType.Write, Messages.EncodeWrite(handle, chunk.Span), ct, SlowOperation);
                if (Messages.DecodeU16(reply.Payload.Span) != chunk.Length)
                    throw new ProtocolException(ErrorCode.DiskFull, "The Next wrote fewer bytes than sent (card full?).");
                data = data[chunk.Length..];
            }
        }

        public async Task CommitAsync(CancellationToken ct = default)
        {
            _closed = true;
            await link.RequestAsync(MessageType.Close, Messages.EncodeClose(handle, CloseMode.Commit), ct, SlowOperation);
        }

        public async Task AbortAsync()
        {
            if (_closed || link.IsFaulted)
                return;
            _closed = true;
            try { await link.RequestAsync(MessageType.Close, Messages.EncodeClose(handle, CloseMode.Abort), CancellationToken.None, SlowOperation); }
            catch (Exception ex) when (ex is ProtocolException or LinkException) { }
        }

        public async ValueTask DisposeAsync() => await AbortAsync();
    }
}
