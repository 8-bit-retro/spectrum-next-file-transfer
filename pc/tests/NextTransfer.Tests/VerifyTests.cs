using NextTransfer.Core;
using NextTransfer.Protocol;
using NextTransfer.Simulator;

namespace NextTransfer.Tests;

/// <summary>Phase 7b: the CRC-32 verify option.</summary>
public class VerifyTests
{
    [Fact]
    public async Task LocalCrc32MatchesReference()
    {
        var path = Path.GetTempFileName();
        try
        {
            var data = Rig.RandomBytes(200_000, 7);
            await File.WriteAllBytesAsync(path, data);
            Assert.Equal(Crc32.Compute(data), await new LocalFileSystem().Crc32Async(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UploadVerifiesEachFile()
    {
        await using var rig = await Rig.StartAsync();
        rig.Engine.VerifyCrc = true;
        File.WriteAllBytes(rig.PcPath("a.bin"), Rig.RandomBytes(70_000, 1));
        File.WriteAllBytes(rig.PcPath("b.bin"), Rig.RandomBytes(5_000, 2));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("a.bin"), rig.PcPath("b.bin")], rig.Next, "C:/");

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(2, job.FilesVerified);
        Assert.Empty(job.Warnings);
        Assert.Equal(File.ReadAllBytes(rig.PcPath("a.bin")), File.ReadAllBytes(rig.SimPath("C:/a.bin")));
    }

    [Fact]
    public async Task DownloadVerifiesEachFile()
    {
        await using var rig = await Rig.StartAsync();
        rig.Engine.VerifyCrc = true;
        File.WriteAllBytes(rig.SimPath("C:/x.bin"), Rig.RandomBytes(9_000, 3));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, ["C:/x.bin"], rig.Local, rig.PcRoot);

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(1, job.FilesVerified);
        Assert.Equal(File.ReadAllBytes(rig.SimPath("C:/x.bin")), File.ReadAllBytes(rig.PcPath("x.bin")));
    }

    [Fact]
    public async Task MismatchCopiesAgain()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { CorruptWrites = [1] });
        rig.Engine.VerifyCrc = true;
        File.WriteAllBytes(rig.PcPath("a.bin"), Rig.RandomBytes(10_000, 4));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("a.bin")], rig.Next, "C:/");

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(1, job.FilesVerified);
        Assert.Contains(job.Warnings, w => w.Contains("CRC-32 mismatch", StringComparison.Ordinal));
        Assert.Equal(File.ReadAllBytes(rig.PcPath("a.bin")), File.ReadAllBytes(rig.SimPath("C:/a.bin")));
    }

    [Fact]
    public async Task SecondMismatchFailsTheJob()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { CorruptWrites = [1, 2] });
        rig.Engine.VerifyCrc = true;
        File.WriteAllBytes(rig.PcPath("a.bin"), Rig.RandomBytes(10_000, 5));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("a.bin")], rig.Next, "C:/");

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Contains("CRC-32 mismatch", job.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyOffByDefault()
    {
        await using var rig = await Rig.StartAsync(new SimulatorOptions { CorruptWrites = [1] });
        File.WriteAllBytes(rig.PcPath("a.bin"), Rig.RandomBytes(1_000, 6));

        var job = await rig.RunAsync(JobOperation.Copy, rig.Local, [rig.PcPath("a.bin")], rig.Next, "C:/");

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(0, job.FilesVerified);
    }
}
