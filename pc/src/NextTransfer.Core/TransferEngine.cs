using System.Diagnostics;
using System.Threading.Channels;
using NextTransfer.Protocol;

namespace NextTransfer.Core;

public enum TransferState { Queued, Planning, Running, Completed, Failed, Cancelled }

public enum ConflictChoice { Overwrite, Skip, KeepBoth, Cancel }

public sealed record ConflictInfo(TransferJob Job, string SourcePath, DirEntry Source, string DestinationPath, DirEntry Existing);

public sealed record ConflictResolution(ConflictChoice Choice, bool ApplyToAll = false);

/// <summary>A queued copy/move. Mutable progress fields are updated by the engine; observe via <see cref="TransferEngine.JobChanged"/>.</summary>
public sealed class TransferJob
{
    internal TransferJob(int id, JobOperation operation, IFileSystem source, IReadOnlyList<string> sourcePaths, IFileSystem destination, string destinationDir)
    {
        Id = id;
        Operation = operation;
        Source = source;
        SourcePaths = sourcePaths;
        Destination = destination;
        DestinationDir = destinationDir;
    }

    public int Id { get; }
    public JobOperation Operation { get; }
    /// <summary>Replaced by the new connection's file system when the job resumes after a link loss.</summary>
    public IFileSystem Source { get; internal set; }
    public IReadOnlyList<string> SourcePaths { get; }
    public IFileSystem Destination { get; internal set; }
    public string DestinationDir { get; }

    public TransferState State { get; internal set; } = TransferState.Queued;
    public int FilesTotal { get; internal set; }
    public int FilesDone { get; internal set; }
    public int FilesSkipped { get; internal set; }
    /// <summary>Files whose CRC-32 matched after the copy (verify option).</summary>
    public int FilesVerified { get; internal set; }
    public long BytesTotal { get; internal set; }
    public long BytesDone { get; internal set; }
    public string CurrentItem { get; internal set; } = string.Empty;
    public double BytesPerSecond { get; internal set; }
    public string? Error { get; internal set; }

    /// <summary>How many times the job carried on over a new connection after the link to the Next dropped.</summary>
    public int Resumes { get; internal set; }
    public IReadOnlyList<string> Warnings => _warnings;

    public TimeSpan? Remaining => BytesPerSecond > 1 && BytesTotal > BytesDone
        ? TimeSpan.FromSeconds((BytesTotal - BytesDone) / BytesPerSecond)
        : null;

    public string Title
    {
        get
        {
            var verb = Operation == JobOperation.Move ? "Move" : "Copy";
            var what = SourcePaths.Count == 1 ? PathUtil.GetName(SourcePaths[0], Source.Separator) : $"{SourcePaths.Count} items";
            return $"{verb} {what} → {Destination.DisplayName} {DestinationDir}";
        }
    }

    internal readonly CancellationTokenSource Cancellation = new();
    internal readonly List<string> _warnings = [];
    internal ConflictResolution? ConflictDefault;
    /// <summary>Resumes in a row with no bytes confirmed since the one before; checked against MaxResumes.</summary>
    internal int ResumesWithoutProgress;
    internal long BytesAtLastResume;

    public void Cancel() => Cancellation.Cancel();
}

/// <summary>Runs transfer jobs one at a time, in order.</summary>
public sealed class TransferEngine : IAsyncDisposable
{
    private readonly Channel<TransferJob> _queue = Channel.CreateUnbounded<TransferJob>();
    private readonly List<TransferJob> _jobs = [];
    private readonly Task _worker;
    private int _nextId;

    public TransferEngine() => _worker = Task.Run(WorkerAsync);

    public int BufferSize { get; set; } = 16 * 1024;

    /// <summary>
    /// Called when the link to the Next drops mid-job, with the dead Next file system. Returns the file system of the
    /// next connection, or null to give up (the job then fails as before). The token expires after <see cref="ResumeWait"/>.
    /// Null (default) = no resume.
    /// </summary>
    public Func<IFileSystem, CancellationToken, Task<IFileSystem?>>? ReconnectAsync { get; set; }

    /// <summary>How long a job waits for the Next to reconnect after a link loss.</summary>
    public TimeSpan ResumeWait { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Link losses in a row, with no bytes confirmed in between, that one job survives before it fails.
    /// A resume after which bytes were confirmed resets the count, so long jobs survive any number of spaced-out losses.</summary>
    public int MaxResumes { get; set; } = 10;

    /// <summary>After each file, compare CRC-32s of source and copy; a mismatch copies the file once more.</summary>
    public bool VerifyCrc { get; set; }

    /// <summary>Asked for each name collision unless an "apply to all" answer is already recorded.</summary>
    public Func<ConflictInfo, Task<ConflictResolution>> ConflictResolver { get; set; } =
        _ => Task.FromResult(new ConflictResolution(ConflictChoice.Skip, true));

    /// <summary>Receives throttled progress (≤2/s plus once per file); used to update the Next's own UI.</summary>
    public Func<TransferJob, StatusNotice, Task>? StatusSink { get; set; }

    /// <summary>Awaited before a job runs and after it ends (before the final STATUS); exceptions are ignored.</summary>
    public Func<TransferJob, Task>? JobStarting { get; set; }
    public Func<TransferJob, Task>? JobEnded { get; set; }

    public event EventHandler<TransferJob>? JobAdded;
    public event EventHandler<TransferJob>? JobChanged;

    public IReadOnlyList<TransferJob> Jobs
    {
        get { lock (_jobs) return [.. _jobs]; }
    }

    /// <param name="conflictDefault">Pre-set answer for every name collision (jobs from the Next); null = ask.</param>
    public TransferJob Enqueue(JobOperation operation, IFileSystem source, IReadOnlyList<string> sourcePaths, IFileSystem destination, string destinationDir,
        ConflictResolution? conflictDefault = null)
    {
        if (sourcePaths.Count == 0)
            throw new ArgumentException("Nothing to transfer.", nameof(sourcePaths));
        var job = new TransferJob(Interlocked.Increment(ref _nextId), operation, source, [.. sourcePaths], destination, destinationDir)
        {
            ConflictDefault = conflictDefault,
        };
        lock (_jobs) _jobs.Add(job);
        JobAdded?.Invoke(this, job);
        _queue.Writer.TryWrite(job);
        return job;
    }

    public Task WhenIdleAsync() => Task.Run(async () =>
    {
        while (Jobs.Any(j => j.State is TransferState.Queued or TransferState.Planning or TransferState.Running))
            await Task.Delay(20);
    });

    private async Task WorkerAsync()
    {
        await foreach (var job in _queue.Reader.ReadAllAsync())
        {
            if (job.Cancellation.IsCancellationRequested)
            {
                job.State = TransferState.Cancelled;
                JobChanged?.Invoke(this, job);
                await SendFinalStatusAsync(job);
                continue;
            }
            await InvokeHookAsync(JobStarting, job);
            try
            {
                await RunAsync(job, job.Cancellation.Token);
                job.State = TransferState.Completed;
            }
            catch (OperationCanceledException)
            {
                job.State = TransferState.Cancelled;
            }
            catch (Exception ex) when (ex is ProtocolException or LinkException or IOException or UnauthorizedAccessException)
            {
                job.State = TransferState.Failed;
                job.Error = ex.Message;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Anything else (e.g. ObjectDisposedException from a link torn down mid-request) used to escape and
                // end this worker silently: the job stayed Running for ever and every later job stayed Queued.
                job.State = TransferState.Failed;
                job.Error = $"{ex.GetType().Name}: {ex.Message}";
            }
            job.CurrentItem = string.Empty;
            JobChanged?.Invoke(this, job);
            await InvokeHookAsync(JobEnded, job);
            await SendFinalStatusAsync(job);
        }
    }

    private static async Task InvokeHookAsync(Func<TransferJob, Task>? hook, TransferJob job)
    {
        if (hook is null)
            return;
        try { await hook(job); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private static bool InvolvesNext(TransferJob job) => job.Source.Side == Side.Next || job.Destination.Side == Side.Next;

    private static StatusNotice MakeNotice(TransferJob job, JobStatusState state) =>
        new((ushort)job.Id, (ushort)Math.Min(job.FilesDone, ushort.MaxValue), (ushort)Math.Min(job.FilesTotal, ushort.MaxValue),
            (uint)Math.Min(job.BytesDone, uint.MaxValue), (uint)Math.Min(job.BytesTotal, uint.MaxValue), job.Error ?? job.CurrentItem, state);

    /// <summary>Tells the Next a job has ended, so its UI can clear the progress line and refresh its panes.</summary>
    private async Task SendFinalStatusAsync(TransferJob job)
    {
        if (StatusSink is not { } sink || !InvolvesNext(job))
            return;
        var state = job.State switch
        {
            TransferState.Completed => JobStatusState.Done,
            TransferState.Cancelled => JobStatusState.Cancelled,
            _ => JobStatusState.Failed,
        };
        try { await sink(job, MakeNotice(job, state)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }   // best effort; must not end the worker
    }

    private sealed record PlanItem(string SourcePath, string RelativePath, DirEntry Entry);

    private async Task RunAsync(TransferJob job, CancellationToken ct)
    {
        var src = job.Source;
        var dst = job.Destination;
        job.State = TransferState.Planning;
        JobChanged?.Invoke(this, job);

        foreach (var path in job.SourcePaths)
        {
            var parent = PathUtil.GetParent(path, src.Separator);
            if (src == dst && PathUtil.IsSameOrBeneath(job.DestinationDir, path, src.Separator))
                throw new ProtocolException(ErrorCode.BadPath, $"Cannot copy '{path}' into itself.");
            if (src == dst && parent is not null && string.Equals(parent, job.DestinationDir, StringComparison.OrdinalIgnoreCase) && job.Operation == JobOperation.Move)
                throw new ProtocolException(ErrorCode.Exists, $"'{path}' is already in that folder.");
        }

        // Fast path: move within one drive of one machine is a rename.
        if (job.Operation == JobOperation.Move && src == dst && job.SourcePaths.All(p => PathUtil.SameDrive(p, job.DestinationDir)))
        {
            await RenameMoveAsync(job, ct);
            return;
        }

        // A link loss while planning starts the plan again on the new connection.
        var plan = await WithResumeAsync(job, async () =>
        {
            var source = job.Source;
            var items = new List<PlanItem>();
            foreach (var path in job.SourcePaths)
            {
                if (PathUtil.IsRoot(path))
                {
                    // Whole drive: copy its contents into a folder named after the drive ("Next_C" / "PC_C").
                    var folder = TopLevelName(source, path, job.Destination);
                    items.Add(new PlanItem(path, folder, new DirEntry(folder, FatAttributes.Directory, 0, null)));
                    await ExpandAsync(source, path, folder, items, job, ct);
                    continue;
                }
                var entry = await source.StatAsync(path, ct) ?? throw new ProtocolException(ErrorCode.NotFound, $"Not found: {path}");
                var name = TopLevelName(source, path, job.Destination);
                items.Add(new PlanItem(path, name, entry));
                if (entry.IsDirectory)
                    await ExpandAsync(source, path, name, items, job, ct);
            }
            return items;
        }, ct);

        job.FilesTotal = plan.Count(p => !p.Entry.IsDirectory);
        job.BytesTotal = plan.Where(p => !p.Entry.IsDirectory).Sum(p => p.Entry.Size);
        job.State = TransferState.Running;
        JobChanged?.Invoke(this, job);

        var copied = new List<PlanItem>();
        var skippedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var progress = new ProgressTracker(this, job);

        foreach (var item in plan)
        {
            ct.ThrowIfCancellationRequested();
            job.CurrentItem = item.RelativePath;

            // Everything up to the copy itself is redone on the new connection after a link loss.
            var target = await WithResumeAsync(job, () => PrepareItemAsync(job, item, skippedDirs, ct), ct);
            if (item.Entry.IsDirectory)
            {
                copied.Add(item);
                continue;
            }
            if (target is null)
                continue;   // skipped

            await progress.FileStartingAsync(item.RelativePath, ct);
            await CopyFileAsync(item, target, job, progress, ct);
            if (VerifyCrc && !await VerifyAsync(job, item, target, ct))
            {
                // One more copy; a second mismatch fails the job (the bad file is left for inspection).
                job._warnings.Add($"'{item.RelativePath}': CRC-32 mismatch, copied again.");
                job.BytesTotal += item.Entry.Size;
                await progress.FileStartingAsync(item.RelativePath, ct);
                await CopyFileAsync(item, target, job, progress, ct);
                if (!await VerifyAsync(job, item, target, ct))
                    throw new IOException($"CRC-32 mismatch after copying twice: {target}");
            }
            job.FilesDone++;
            copied.Add(item);
            await progress.FileDoneAsync(ct);
        }

        if (job.Operation == JobOperation.Move)
            await DeleteSourcesAsync(job, copied, skippedDirs, ct);
    }

    /// <summary>Creates a folder, or settles a file's target name (conflicts, size). Returns null when the file is skipped.</summary>
    private async Task<string?> PrepareItemAsync(TransferJob job, PlanItem item, HashSet<string> skippedDirs, CancellationToken ct)
    {
        var dst = job.Destination;
        var target = CombineRelative(dst, job.DestinationDir, item.RelativePath);

        if (item.Entry.IsDirectory)
        {
            var existing = await dst.StatAsync(target, ct);
            if (existing is null)
                await dst.CreateDirectoryAsync(target, ct);
            else if (!existing.IsDirectory)
                throw new ProtocolException(ErrorCode.Exists, $"A file is in the way of folder '{target}'.");
            return target;
        }

        if (item.Entry.Size > dst.MaxFileSize)
        {
            job._warnings.Add($"Skipped '{item.RelativePath}': too large for {dst.DisplayName}.");
            Skip(job, item, skippedDirs);
            return null;
        }

        var existingFile = await dst.StatAsync(target, ct);
        if (existingFile is null)
            return target;
        if (existingFile.IsDirectory)
            throw new ProtocolException(ErrorCode.Exists, $"A folder is in the way of file '{target}'.");
        var resolution = job.ConflictDefault ?? await ConflictResolver(new ConflictInfo(job, item.SourcePath, item.Entry, target, existingFile));
        if (resolution.ApplyToAll)
            job.ConflictDefault = resolution;
        switch (resolution.Choice)
        {
            case ConflictChoice.Cancel:
                throw new OperationCanceledException();
            case ConflictChoice.Skip:
                Skip(job, item, skippedDirs);
                return null;
            case ConflictChoice.KeepBoth:
                return await UniqueNameAsync(dst, target, ct);
            default:
                return target;
        }
    }

    /// <summary>Runs a step that can be repeated from scratch, resuming on a new connection after a link loss.</summary>
    private async Task<T> WithResumeAsync<T>(TransferJob job, Func<Task<T>> step, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                return await step();
            }
            catch (LinkException)
            {
                if (DeadSide(job) is not { } dead || !await TryResumeAsync(job, dead, ct))
                    throw;
            }
        }
    }

    /// <summary>The Next file system a link loss came from: one whose link is down, else the job's Next side.</summary>
    private static IFileSystem? DeadSide(TransferJob job) =>
        new[] { job.Source, job.Destination }.FirstOrDefault(fs => fs.Side == Side.Next && !fs.IsAvailable)
        ?? new[] { job.Source, job.Destination }.FirstOrDefault(fs => fs.Side == Side.Next);

    /// <summary>Waits for the Next to reconnect and swaps the new file system into the job.</summary>
    private async Task<bool> TryResumeAsync(TransferJob job, IFileSystem dead, CancellationToken ct)
    {
        if (job.BytesDone > job.BytesAtLastResume)
            job.ResumesWithoutProgress = 0;
        if (ReconnectAsync is not { } hook || job.ResumesWithoutProgress >= MaxResumes)
            return false;
        var lostAt = job.BytesDone;
        var clock = Stopwatch.StartNew();
        var item = job.CurrentItem;
        job.CurrentItem = "Link lost: waiting for the Next to reconnect…";
        JobChanged?.Invoke(this, job);
        IFileSystem? fresh = null;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            wait.CancelAfter(ResumeWait);
            try { fresh = await hook(dead, wait.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        job.CurrentItem = item;
        if (fresh is null || ReferenceEquals(fresh, dead))
        {
            JobChanged?.Invoke(this, job);
            return false;
        }
        if (ReferenceEquals(job.Source, dead))
            job.Source = fresh;
        if (ReferenceEquals(job.Destination, dead))
            job.Destination = fresh;
        job.Resumes++;
        job.ResumesWithoutProgress++;
        job.BytesAtLastResume = job.BytesDone;
        job._warnings.Add($"Link lost at {lostAt:N0} bytes; resumed after {clock.Elapsed.TotalSeconds:F0} s.");
        JobChanged?.Invoke(this, job);
        return true;
    }

    private static void Skip(TransferJob job, PlanItem item, HashSet<string> skippedDirs)
    {
        job.FilesSkipped++;
        job.BytesTotal -= item.Entry.Size;
        // Ancestors of a skipped file must survive a move.
        var parent = PathUtil.GetParent(item.SourcePath, job.Source.Separator);
        while (!string.IsNullOrEmpty(parent))
        {
            skippedDirs.Add(parent);
            parent = PathUtil.GetParent(parent, job.Source.Separator);
        }
    }

    private async Task ExpandAsync(IFileSystem src, string dir, string relative, List<PlanItem> plan, TransferJob job, CancellationToken ct)
    {
        job.CurrentItem = relative;
        JobChanged?.Invoke(this, job);
        var children = await src.ListAsync(dir, ct);
        foreach (var child in children.OrderBy(c => c.IsDirectory).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var childPath = PathUtil.Combine(dir, child.Name, src.Separator);
            var childRelative = relative + "/" + job.Destination.SanitiseName(child.Name);
            plan.Add(new PlanItem(childPath, childRelative, child));
            if (child.IsDirectory)
                await ExpandAsync(src, childPath, childRelative, plan, job, ct);
        }
    }

    /// <summary>
    /// The name a top-level source item gets in the destination folder: a whole drive becomes a folder named after it
    /// ("Next_C" / "PC_C"), anything else keeps its (sanitised) name.
    /// </summary>
    public static string TopLevelName(IFileSystem source, string path, IFileSystem destination) =>
        PathUtil.IsRoot(path)
            ? $"{(source.Side == Side.Next ? "Next" : "PC")}_{path[0]}"
            : destination.SanitiseName(PathUtil.GetName(path, source.Separator));

    private static string CombineRelative(IFileSystem fs, string baseDir, string relative)
    {
        var path = baseDir;
        foreach (var part in relative.Split('/'))
            path = PathUtil.Combine(path, part, fs.Separator);
        return path;
    }

    /// <summary>
    /// Copies one file. After a link loss the side on the dead link is reopened at the last confirmed offset on the
    /// new connection, and the other side (which never dropped) carries on, so the copy continues where it stopped.
    /// </summary>
    private async Task CopyFileAsync(PlanItem item, string target, TransferJob job, ProgressTracker progress, CancellationToken ct)
    {
        IFileReader? reader = null;
        IFileWriter? writer = null;
        var writerResumable = false;
        var buffer = new byte[BufferSize];
        var pending = 0;          // bytes in buffer read but not yet confirmed written
        long done = 0;            // bytes the writer confirmed
        long expected = -1;
        try
        {
            while (true)
            {
                try
                {
                    reader ??= done + pending == 0
                        ? await job.Source.OpenReadAsync(item.SourcePath, ct)
                        : await ((IResumableFileSystem)job.Source).OpenReadAsync(item.SourcePath, done + pending, ct);
                    if (expected < 0)
                        expected = reader.Size;
                    if (writer is null)
                    {
                        if (job.Destination is IResumableFileSystem { CanResume: true } resumable)
                        {
                            writer = await resumable.OpenWriteAsync(target, expected, item.Entry.Modified, done == 0 ? null : done, ct);
                            writerResumable = true;
                        }
                        else
                            writer = await job.Destination.OpenWriteAsync(target, expected, item.Entry.Modified, ct);
                    }
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (pending == 0)
                        {
                            pending = await reader.ReadAsync(buffer, ct);
                            if (pending == 0)
                                break;
                        }
                        await writer.WriteAsync(buffer.AsMemory(0, pending), ct);
                        var n = pending;
                        done += n;
                        pending = 0;
                        await progress.BytesAsync(n, ct);
                    }
                    if (done != expected)
                        job._warnings.Add($"'{item.RelativePath}': size changed during copy ({expected} → {done} bytes).");
                    await writer.CommitAsync(ct);
                    break;
                }
                catch (LinkException)
                {
                    if (DeadSide(job) is not { } dead)
                        throw;
                    var readerDead = ReferenceEquals(job.Source, dead);
                    var writerDead = ReferenceEquals(job.Destination, dead);
                    // Only a Next that can seek / keep a partial file can continue mid-file.
                    if (readerDead && done + pending > 0 && job.Source is not IResumableFileSystem { CanResume: true })
                        throw;
                    if (writerDead && done > 0 && !writerResumable)
                        throw;
                    if (!await TryResumeAsync(job, dead, ct))
                    {
                        if (writerDead && writerResumable)
                            job._warnings.Add($"A partial copy may be left on the Next: {target}");
                        throw;
                    }
                    if (readerDead)
                    {
                        await DisposeQuietlyAsync(reader);
                        reader = null;
                    }
                    if (writerDead)
                    {
                        await DisposeQuietlyAsync(writer);   // the dead link turns its abort into a no-op
                        writer = null;
                    }
                }
            }
        }
        catch
        {
            if (writer is not null)
                await writer.AbortAsync();
            throw;
        }
        finally
        {
            await DisposeQuietlyAsync(reader);
            await DisposeQuietlyAsync(writer);
        }
        // Keep byte totals honest if the file size differed from the listing.
        job.BytesTotal += done - item.Entry.Size;
    }

    /// <summary>
    /// Compares the CRC-32 of the source and the copy, each computed where the file lives (the Next reads it back from
    /// its card). True when they match, or when either side cannot compute a CRC.
    /// </summary>
    private async Task<bool> VerifyAsync(TransferJob job, PlanItem item, string target, CancellationToken ct)
    {
        if (job.Source is not IChecksumFileSystem || job.Destination is not IChecksumFileSystem)
        {
            // Say so once per job rather than skip in silence (a wrapper hid the interface on the bench, 2026-11-24).
            const string notVerified = "Not verified: one side cannot compute a CRC-32.";
            if (!job._warnings.Contains(notVerified))
                job._warnings.Add(notVerified);
            return true;
        }
        var name = job.CurrentItem;
        job.CurrentItem = $"Verifying {item.RelativePath}";
        JobChanged?.Invoke(this, job);
        var (source, copy) = await WithResumeAsync(job, async () =>
        {
            // Re-read the file systems each attempt: a resume swaps in the new connection's.
            var a = ((IChecksumFileSystem)job.Source).Crc32Async(item.SourcePath, ct);
            var b = ((IChecksumFileSystem)job.Destination).Crc32Async(target, ct);
            await Task.WhenAll(a, b);
            return (a.Result, b.Result);
        }, ct);
        job.CurrentItem = name;
        if (source != copy)
            return false;
        job.FilesVerified++;
        return true;
    }

    private static async Task DisposeQuietlyAsync(IAsyncDisposable? d)
    {
        if (d is null)
            return;
        try { await d.DisposeAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private async Task RenameMoveAsync(TransferJob job, CancellationToken ct)
    {
        var fs = job.Source;
        job.FilesTotal = job.SourcePaths.Count;
        job.State = TransferState.Running;
        foreach (var path in job.SourcePaths)
        {
            ct.ThrowIfCancellationRequested();
            var target = PathUtil.Combine(job.DestinationDir, PathUtil.GetName(path, fs.Separator), fs.Separator);
            job.CurrentItem = path;
            JobChanged?.Invoke(this, job);
            var existing = await fs.StatAsync(target, ct);
            if (existing is not null)
            {
                var source = await fs.StatAsync(path, ct) ?? throw new ProtocolException(ErrorCode.NotFound, path);
                var resolution = job.ConflictDefault ?? await ConflictResolver(new ConflictInfo(job, path, source, target, existing));
                if (resolution.ApplyToAll)
                    job.ConflictDefault = resolution;
                switch (resolution.Choice)
                {
                    case ConflictChoice.Cancel:
                        throw new OperationCanceledException();
                    case ConflictChoice.Skip:
                        job.FilesSkipped++;
                        continue;
                    case ConflictChoice.KeepBoth:
                        target = await UniqueNameAsync(fs, target, ct);
                        break;
                    case ConflictChoice.Overwrite when existing.IsDirectory || source.IsDirectory:
                        throw new ProtocolException(ErrorCode.Exists, $"Cannot overwrite folder '{target}' by renaming; use copy.");
                    case ConflictChoice.Overwrite:
                        await fs.DeleteFileAsync(target, ct);
                        break;
                }
            }
            await fs.RenameAsync(path, target, ct);
            job.FilesDone++;
        }
    }

    private async Task DeleteSourcesAsync(TransferJob job, List<PlanItem> copied, HashSet<string> skippedDirs, CancellationToken ct)
    {
        foreach (var item in copied.Where(i => !i.Entry.IsDirectory))
        {
            ct.ThrowIfCancellationRequested();
            // After a link loss the delete is repeated; if it had already happened, the file is simply gone.
            await WithResumeAsync(job, async () =>
            {
                try { await job.Source.DeleteFileAsync(item.SourcePath, ct); }
                catch (ProtocolException ex) when (ex.Code == ErrorCode.NotFound) { }
                return true;
            }, ct);
        }
        foreach (var item in copied.Where(i => i.Entry.IsDirectory && !PathUtil.IsRoot(i.SourcePath)).Reverse())
        {
            if (skippedDirs.Contains(item.SourcePath))
                continue;
            await WithResumeAsync(job, async () =>
            {
                try { await job.Source.DeleteDirectoryAsync(item.SourcePath, ct); }
                catch (ProtocolException ex) when (ex.Code == ErrorCode.NotEmpty)
                {
                    job._warnings.Add($"Kept '{item.SourcePath}': not empty.");
                }
                catch (ProtocolException ex) when (ex.Code == ErrorCode.NotFound) { }   // already gone (repeated after a link loss)
                return true;
            }, ct);
        }
    }

    private static async Task<string> UniqueNameAsync(IFileSystem fs, string path, CancellationToken ct)
    {
        var dir = PathUtil.GetParent(path, fs.Separator)!;
        var name = PathUtil.GetName(path, fs.Separator);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = PathUtil.Combine(dir, $"{stem} ({i}){ext}", fs.Separator);
            if (await fs.StatAsync(candidate, ct) is null)
                return candidate;
        }
        throw new ProtocolException(ErrorCode.Exists, $"No free name for '{path}'.");
    }

    /// <summary>Throttles UI and Next STATUS updates and keeps an exponentially smoothed rate.</summary>
    private sealed class ProgressTracker(TransferEngine engine, TransferJob job)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastUiTicks, _lastStatusTicks, _rateBytes, _rateTicks;

        public Task FileStartingAsync(string name, CancellationToken ct)
        {
            job.CurrentItem = name;
            engine.JobChanged?.Invoke(engine, job);
            return SendStatusAsync(ct);
        }

        public Task FileDoneAsync(CancellationToken ct)
        {
            engine.JobChanged?.Invoke(engine, job);
            return Task.CompletedTask;
        }

        public async Task BytesAsync(int count, CancellationToken ct)
        {
            job.BytesDone += count;
            _rateBytes += count;
            var now = _clock.ElapsedMilliseconds;
            if (now - _rateTicks >= 500)
            {
                var instant = _rateBytes * 1000.0 / (now - _rateTicks);
                job.BytesPerSecond = job.BytesPerSecond == 0 ? instant : job.BytesPerSecond * 0.7 + instant * 0.3;
                _rateBytes = 0;
                _rateTicks = now;
            }
            if (now - _lastUiTicks >= 100)
            {
                _lastUiTicks = now;
                engine.JobChanged?.Invoke(engine, job);
            }
            if (now - _lastStatusTicks >= 500)
                await SendStatusAsync(ct);
        }

        private async Task SendStatusAsync(CancellationToken ct)
        {
            _lastStatusTicks = _clock.ElapsedMilliseconds;
            if (engine.StatusSink is null || !InvolvesNext(job))
                return;
            await engine.StatusSink(job, MakeNotice(job, JobStatusState.Running));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        foreach (var job in Jobs)
            job.Cancel();
        await _worker;
    }
}
