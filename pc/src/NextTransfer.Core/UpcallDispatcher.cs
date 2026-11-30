using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>Serves the Next's upcalls: browsing and changing the PC's files, and submitting jobs to the transfer engine.</summary>
/// <param name="recycle">Deletes a PC file or folder for PC_DELETE (the app sends it to the Recycle Bin); null = permanent delete.</param>
public sealed class UpcallDispatcher(LocalFileSystem local, TransferEngine engine, NextConnection connection, Func<string, Task>? recycle = null)
{
    public event EventHandler<TransferJob>? JobSubmitted;

    public void Attach() => connection.Link.UpcallHandler = HandleAsync;

    private async Task<byte[]> HandleAsync(Frame frame, CancellationToken ct)
    {
        switch (frame.Type)
        {
            case MessageType.PcDrives:
                return Messages.EncodeDrives(await local.GetDrivesAsync(ct));

            case MessageType.PcList:
            {
                var (offset, path) = Messages.DecodeListRequest(frame.Payload.Span);
                var entries = (await local.ListAsync(path, ct))
                    .Where(e => !e.Attributes.HasFlag(FatAttributes.System))
                    .OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return Messages.EncodeListPage(entries, offset, out _);
            }

            case MessageType.Job:
            {
                var request = Messages.DecodeJob(frame.Payload.Span);
                IFileSystem Pick(Side side) => side == Side.Pc ? local : connection.FileSystem;
                ConflictResolution? policy = request.Conflict switch
                {
                    JobConflictPolicy.Overwrite => new(ConflictChoice.Overwrite, true),
                    JobConflictPolicy.Skip => new(ConflictChoice.Skip, true),
                    JobConflictPolicy.KeepBoth => new(ConflictChoice.KeepBoth, true),
                    _ => null,
                };
                var job = engine.Enqueue(request.Operation, Pick(request.Source), request.Paths, Pick(request.Destination), request.DestinationDir, policy);
                JobSubmitted?.Invoke(this, job);
                return Messages.EncodeU16((ushort)job.Id);
            }

            case MessageType.Cancel:
            {
                var id = Messages.DecodeU16(frame.Payload.Span);
                engine.Jobs.FirstOrDefault(j => j.Id == id)?.Cancel();
                return [];
            }

            case MessageType.PcMkDir:
                await local.CreateDirectoryAsync(Messages.DecodePath(frame.Payload.Span), ct);
                return [];

            case MessageType.PcRename:
            {
                var (from, to) = Messages.DecodeRename(frame.Payload.Span);
                await local.RenameAsync(from, to, ct);
                return [];
            }

            case MessageType.PcDelete:
                await DeleteAsync(Messages.DecodePath(frame.Payload.Span));
                return [];

            default:
                throw new ProtocolException(ErrorCode.Unsupported, $"Unknown upcall 0x{(byte)frame.Type:X2}.");
        }
    }

    private async Task DeleteAsync(string path)
    {
        var isDir = Directory.Exists(path);
        if (!isDir && !File.Exists(path))
            throw new ProtocolException(ErrorCode.NotFound, $"Not found: {path}");
        if (Path.GetPathRoot(path) == Path.GetFullPath(path))
            throw new ProtocolException(ErrorCode.AccessDenied, "Will not delete a drive root.");
        if (recycle is not null)
        {
            await recycle(path);
            return;
        }
        await Task.Run(() =>
        {
            if (isDir)
                Directory.Delete(path, recursive: true);
            else
                File.Delete(path);
        });
    }
}
