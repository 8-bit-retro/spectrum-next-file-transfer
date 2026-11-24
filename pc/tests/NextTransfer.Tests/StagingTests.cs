using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.Tests;

/// <summary>Phase 7c: staging Next items for a drag out to Explorer.</summary>
public class StagingTests
{
    [Fact]
    public async Task StagedPathsMatchWhatTheEngineWrites()
    {
        await using var rig = await Rig.StartAsync();
        Directory.CreateDirectory(rig.SimPath("C:/games/sub"));
        File.WriteAllBytes(rig.SimPath("C:/games/sub/x.tap"), Rig.RandomBytes(3_000, 1));
        File.WriteAllBytes(rig.SimPath("C:/a.bin"), Rig.RandomBytes(9_000, 2));
        var staging = new StagingArea(rig.PcPath("drag"));
        var folder = staging.CreateFolder();
        string[] sources = ["C:/games", "C:/a.bin"];

        var expected = StagingArea.StagedPaths(rig.Next, sources, rig.Local, folder);
        var job = await rig.RunAsync(JobOperation.Copy, rig.Next, sources, rig.Local, folder);

        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal([Path.Combine(folder, "games"), Path.Combine(folder, "a.bin")], expected);
        Assert.True(Directory.Exists(expected[0]));
        Assert.True(File.Exists(Path.Combine(expected[0], "sub", "x.tap")));
        Assert.Equal(File.ReadAllBytes(rig.SimPath("C:/a.bin")), File.ReadAllBytes(expected[1]));
    }

    [Fact]
    public void TopLevelNameOfADriveIsAFolderNamedAfterIt()
    {
        var local = new LocalFileSystem();
        Assert.Equal("PC_C", TransferEngine.TopLevelName(local, @"C:\", local));
        Assert.Equal("a_b.txt", TransferEngine.TopLevelName(local, @"C:\x\a_b.txt", local));
    }

    [Fact]
    public void PurgeRemovesOnlyOldFolders()
    {
        var root = Directory.CreateTempSubdirectory("nxft-drag-").FullName;
        try
        {
            var staging = new StagingArea(root);
            var old = staging.CreateFolder();
            File.WriteAllText(Path.Combine(old, "f.txt"), "x");
            Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddHours(-2));
            var recent = staging.CreateFolder();

            Assert.Equal(1, staging.Purge(DateTime.UtcNow.AddMinutes(-10)));
            Assert.False(Directory.Exists(old));
            Assert.True(Directory.Exists(recent));
            Assert.Equal(0, new StagingArea(Path.Combine(root, "missing")).Purge(DateTime.UtcNow));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
