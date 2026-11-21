using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>Serves the Next's upcalls: browsing the PC and submitting jobs to the transfer engine.</summary>
public sealed class UpcallDispatcher(LocalFileSystem local, TransferEngine engine, NextConnection connection)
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
                var job = engine.Enqueue(request.Operation, Pick(request.Source), request.Paths, Pick(request.Destination), request.DestinationDir);
                JobSubmitted?.Invoke(this, job);
                return Messages.EncodeU16((ushort)job.Id);
            }

            case MessageType.Cancel:
            {
                var id = Messages.DecodeU16(frame.Payload.Span);
                engine.Jobs.FirstOrDefault(j => j.Id == id)?.Cancel();
                return [];
            }

            default:
                throw new ProtocolException(ErrorCode.Unsupported, $"Unknown upcall 0x{(byte)frame.Type:X2}.");
        }
    }
}
