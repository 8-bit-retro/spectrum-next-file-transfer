using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.Tests;

public class EngineTests
{
    /// <summary>A local file system whose readers fail with the given exception on the first read.</summary>
    private sealed class FailingReadFileSystem(LocalFileSystem inner, Func<Exception> failure) : IFileSystem
    {
        public Side Side => inner.Side;
        public string DisplayName => inner.DisplayName;
        public char Separator => inner.Separator;
        public bool IsAvailable => inner.IsAvailable;
        public long MaxFileSize => inner.MaxFileSize;
        public string SanitiseName(string name) => inner.SanitiseName(name);
        public Task<IReadOnlyList<DriveRecord>> GetDrivesAsync(CancellationToken ct = default) => inner.GetDrivesAsync(ct);
        public Task<IReadOnlyList<DirEntry>> ListAsync(string path, CancellationToken ct = default) => inner.ListAsync(path, ct);
        public Task<DirEntry?> StatAsync(string path, CancellationToken ct = default) => inner.StatAsync(path, ct);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
        public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) => inner.DeleteDirectoryAsync(path, ct);
        public Task RenameAsync(string from, string to, CancellationToken ct = default) => inner.RenameAsync(from, to, ct);
        public Task<IFileWriter> OpenWriteAsync(string path, long size, DateTime? modified, CancellationToken ct = default) =>
            inner.OpenWriteAsync(path, size, modified, ct);

        public async Task<IFileReader> OpenReadAsync(string path, CancellationToken ct = default) =>
            new Reader(await inner.OpenReadAsync(path, ct), failure);

        private sealed class Reader(IFileReader inner, Func<Exception> failure) : IFileReader
        {
            public long Size => inner.Size;
            public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw failure();
            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    [Fact]
    public async Task UnexpectedExceptionFailsTheJobAndTheWorkerCarriesOn()
    {
        var root = Directory.CreateTempSubdirectory("nxft-engine-").FullName;
        try
        {
            var src = Path.Combine(root, "src");
            var dst = Path.Combine(root, "dst");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            var file = Path.Combine(src, "a.bin");
            await File.WriteAllBytesAsync(file, new byte[10_000]);

            var local = new LocalFileSystem();
            await using var engine = new TransferEngine
            {
                ConflictResolver = _ => Task.FromResult(new ConflictResolution(ConflictChoice.Overwrite, true)),
            };
            var failing = new FailingReadFileSystem(local, () => new ObjectDisposedException("NextLink"));

            var bad = engine.Enqueue(JobOperation.Copy, failing, [file], local, dst);
            var good = engine.Enqueue(JobOperation.Copy, local, [file], local, dst);
            await engine.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(TransferState.Failed, bad.State);
            Assert.Contains(nameof(ObjectDisposedException), bad.Error);
            Assert.Equal(TransferState.Completed, good.State);
            Assert.Equal(10_000, new FileInfo(Path.Combine(dst, "a.bin")).Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
