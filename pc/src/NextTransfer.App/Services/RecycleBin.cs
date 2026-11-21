using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NextTransfer.App.Services;

/// <summary>Sends local files and folders to the Windows Recycle Bin via the shell (SHFileOperation, FO_DELETE + FOF_ALLOWUNDO).</summary>
public static class RecycleBin
{
    private const uint FO_DELETE = 3;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    /// <summary>
    /// Recycles <paramref name="paths"/> in one shell operation (the shell shows its own progress UI and, where an item
    /// cannot be recycled — e.g. a network share — asks before deleting it permanently). Call on the UI thread.
    /// </summary>
    /// <returns>False if the user aborted part of the operation.</returns>
    /// <exception cref="Win32Exception">The shell reported a failure.</exception>
    public static bool Send(IReadOnlyList<string> paths, Window? owner)
    {
        if (paths.Count == 0)
            return true;
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle,
            wFunc = FO_DELETE,
            // Double-null-terminated list; the marshaller appends the final terminator.
            pFrom = string.Join('\0', paths) + '\0',
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING,
        };
        var result = SHFileOperation(ref op);
        if (result != 0 && op.fAnyOperationsAborted == 0)
            throw new Win32Exception(result, $"Could not move to the Recycle Bin (shell error 0x{result:X}).");
        return op.fAnyOperationsAborted == 0;
    }
}
