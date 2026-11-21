using System.Globalization;
using System.IO;
using NextTransfer.App.Services;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.App.ViewModels;

public enum ItemKind { Drive, Folder, File }

/// <summary>One row in a file pane: a drive (in the drive list) or a directory entry.</summary>
public sealed class FileItemViewModel
{
    private FileItemViewModel(ItemKind kind, string name, string fullPath, long size, DateTime? modified, string type, string sizeText, bool dimmed)
    {
        Kind = kind;
        Name = name;
        FullPath = fullPath;
        Size = size;
        Modified = modified;
        TypeText = type;
        SizeText = sizeText;
        IsDimmed = dimmed;
    }

    public ItemKind Kind { get; }
    public string Name { get; }
    public string FullPath { get; }
    public long Size { get; }
    public DateTime? Modified { get; }
    public string TypeText { get; }
    public string SizeText { get; }
    public bool IsDimmed { get; }
    public bool IsContainer => Kind != ItemKind.File;

    public string ModifiedText => Modified?.ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>Segoe Fluent Icons / MDL2 glyph.</summary>
    public string Glyph => Kind switch
    {
        ItemKind.Drive => "",
        ItemKind.Folder => "",
        _ => "",
    };

    public static FileItemViewModel FromEntry(DirEntry entry, string dir, char sep)
    {
        var path = PathUtil.Combine(dir, entry.Name, sep);
        var dimmed = (entry.Attributes & (FatAttributes.Hidden | FatAttributes.System)) != 0;
        if (entry.IsDirectory)
            return new FileItemViewModel(ItemKind.Folder, entry.Name, path, 0, entry.Modified, "Folder", string.Empty, dimmed);
        var ext = Path.GetExtension(entry.Name);
        var type = ext.Length > 1 ? $"{ext[1..].ToUpperInvariant()} file" : "File";
        return new FileItemViewModel(ItemKind.File, entry.Name, path, entry.Size, entry.Modified, type, Format.Size(entry.Size), dimmed);
    }

    public static FileItemViewModel FromDrive(DriveRecord drive, char sep)
    {
        var name = string.IsNullOrWhiteSpace(drive.Label) ? $"{drive.Letter}:" : $"{drive.Letter}: {drive.Label}";
        var type = drive.Flags.HasFlag(DriveFlags.RamDrive) ? "RAM drive"
            : drive.Flags.HasFlag(DriveFlags.Removable) ? "Removable drive"
            : "Drive";
        if (drive.Flags.HasFlag(DriveFlags.ReadOnly))
            type += " (read-only)";
        var total = drive.TotalKiB * 1024L;
        var free = drive.FreeKiB * 1024L;
        var sizeText = total > 0 ? $"{Format.Size(free)} free" : string.Empty;
        return new FileItemViewModel(ItemKind.Drive, name, PathUtil.Root(drive.Letter, sep), total, null, type, sizeText, false);
    }
}

public sealed record DriveOption(char Letter, string Display, string Root, long FreeBytes);

public sealed record CrumbViewModel(string Label, string Path, bool IsFirst);
