using System.Collections.Concurrent;
using System.Diagnostics;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.Bench;

/// <summary>
/// Records the calls in progress so a hung job can be located: .NET 11 runtime-async chains do not show in
/// dotnet-dump's dumpasync. Report() lists every call still running and how long it has been waiting.
/// </summary>
internal static class InFlight
{
    private static readonly ConcurrentDictionary<long, (string What, long Started)> Calls = new();
    private static long _next;

    /// <summary>Optional call trace (--trace): logs each tracked call as it starts and ends.</summary>
    public static Action<string>? Trace { get; set; }

    public static async Task<T> Track<T>(string what, Func<Task<T>> call)
    {
        var id = Interlocked.Increment(ref _next);
        var started = Stopwatch.GetTimestamp();
        Calls[id] = (what, started);
        Trace?.Invoke($"call {what}");
        var outcome = "ok";
        try { return await call(); }
        catch (Exception ex) { outcome = $"{ex.GetType().Name}: {ex.Message}"; throw; }
        finally
        {
            Calls.TryRemove(id, out _);
            Trace?.Invoke($"done {what} in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms: {outcome}");
        }
    }

    public static Task Track(string what, Func<Task> call) => Track(what, async () => { await call(); return 0; });

    public static IEnumerable<string> Report() => Calls.Values.OrderBy(c => c.Started)
        .Select(c => $"  in flight {Stopwatch.GetElapsedTime(c.Started).TotalSeconds,6:F1} s: {c.What}");
}

internal sealed class TracingFileSystem(IFileSystem inner, string tag) : IResumableFileSystem, IChecksumFileSystem
{
    public IFileSystem Inner => inner;
    public bool CanResume => inner is IResumableFileSystem { CanResume: true };

    public Side Side => inner.Side;
    public string DisplayName => inner.DisplayName;
    public char Separator => inner.Separator;
    public bool IsAvailable => inner.IsAvailable;
    public long MaxFileSize => inner.MaxFileSize;
    public string SanitiseName(string name) => inner.SanitiseName(name);

    public Task<IReadOnlyList<DriveRecord>> GetDrivesAsync(CancellationToken ct = default) =>
        InFlight.Track($"{tag} GetDrives", () => inner.GetDrivesAsync(ct));
    public Task<IReadOnlyList<DirEntry>> ListAsync(string path, CancellationToken ct = default) =>
        InFlight.Track($"{tag} List {path}", () => inner.ListAsync(path, ct));
    public Task<DirEntry?> StatAsync(string path, CancellationToken ct = default) =>
        InFlight.Track($"{tag} Stat {path}", () => inner.StatAsync(path, ct));
    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        InFlight.Track($"{tag} MkDir {path}", () => inner.CreateDirectoryAsync(path, ct));
    public Task DeleteFileAsync(string path, CancellationToken ct = default) =>
        InFlight.Track($"{tag} Delete {path}", () => inner.DeleteFileAsync(path, ct));
    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) =>
        InFlight.Track($"{tag} RmDir {path}", () => inner.DeleteDirectoryAsync(path, ct));
    public Task RenameAsync(string from, string to, CancellationToken ct = default) =>
        InFlight.Track($"{tag} Rename {from}", () => inner.RenameAsync(from, to, ct));

    public Task<uint> Crc32Async(string path, CancellationToken ct = default) =>
        InFlight.Track($"{tag} Crc32 {path}", () => inner is IChecksumFileSystem c
            ? c.Crc32Async(path, ct)
            : throw new NotSupportedException($"{inner.DisplayName} cannot compute a CRC-32."));

    public async Task<IFileReader> OpenReadAsync(string path, CancellationToken ct = default) =>
        new Reader(await InFlight.Track($"{tag} OpenRead {path}", () => inner.OpenReadAsync(path, ct)), $"{tag} {path}");

    public async Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, CancellationToken ct = default) =>
        new Writer(await InFlight.Track($"{tag} OpenWrite {path}", () => inner.OpenWriteAsync(path, size, modified, ct)), $"{tag} {path}");

    public async Task<IFileReader> OpenReadAsync(string path, long offset, CancellationToken ct = default) =>
        new Reader(await InFlight.Track($"{tag} OpenRead {path} @{offset}", () => ((IResumableFileSystem)inner).OpenReadAsync(path, offset, ct)), $"{tag} {path}");

    public async Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, long? resumeAt, CancellationToken ct = default) =>
        new Writer(await InFlight.Track($"{tag} OpenWrite {path} @{resumeAt}", () => ((IResumableFileSystem)inner).OpenWriteAsync(path, size, modified, resumeAt, ct)), $"{tag} {path}");

    private sealed class Reader(IFileReader inner, string tag) : IFileReader
    {
        public long Size => inner.Size;
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            await InFlight.Track($"{tag} Read", () => inner.ReadAsync(buffer, ct).AsTask());
        public async ValueTask DisposeAsync() =>
            await InFlight.Track($"{tag} Reader.Dispose", () => inner.DisposeAsync().AsTask());
    }

    private sealed class Writer(IFileWriter inner, string tag) : IFileWriter
    {
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
            await InFlight.Track($"{tag} Write", () => inner.WriteAsync(data, ct).AsTask());
        public Task CommitAsync(CancellationToken ct = default) => InFlight.Track($"{tag} Commit", () => inner.CommitAsync(ct));
        public Task AbortAsync() => InFlight.Track($"{tag} Abort", inner.AbortAsync);
        public async ValueTask DisposeAsync() =>
            await InFlight.Track($"{tag} Writer.Dispose", () => inner.DisposeAsync().AsTask());
    }
}
