namespace NextTransfer.Core;

/// <summary>
/// Temporary folders that Next items are copied into when they are dragged out to Windows Explorer: Explorer can only
/// take real files, and the drop target folder is not known to the source, so the items are staged first and Explorer
/// copies them from here (phase 7c). One folder per drag; old folders are purged.
/// </summary>
public sealed class StagingArea(string root)
{
    public static string DefaultRoot { get; } = Path.Combine(Path.GetTempPath(), "NXFT", "drag");

    public string Root => root;

    /// <summary>Creates an empty, uniquely named folder for one drag.</summary>
    public string CreateFolder()
    {
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>The paths the engine will produce in <paramref name="folder"/> when it copies <paramref name="paths"/> there.</summary>
    public static string[] StagedPaths(IFileSystem source, IReadOnlyList<string> paths, IFileSystem destination, string folder) =>
        [.. paths.Select(p => Path.Combine(folder, TransferEngine.TopLevelName(source, p, destination)))];

    /// <summary>Deletes drag folders created before <paramref name="cutoffUtc"/>; returns how many went. Errors are ignored
    /// (a folder may still be in use by an Explorer copy).</summary>
    public int Purge(DateTime cutoffUtc)
    {
        if (!Directory.Exists(root))
            return 0;
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Directory.GetCreationTimeUtc(dir) >= cutoffUtc)
                    continue;
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }
}
