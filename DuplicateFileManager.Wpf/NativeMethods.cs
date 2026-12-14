using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DuplicateFileManager.Wpf;

internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInformation
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    private const int FileIdInfoClass = 18;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileIdInformation information, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOperationInfo
    {
        public IntPtr Owner;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOperationInfo operation);

    /// <summary>
    /// Moves one file to the Recycle Bin without any prompt, except that Windows asks the user first if the file
    /// can't be recycled (for example it is bigger than the Recycle Bin) and would be deleted permanently instead.
    /// </summary>
    public static RecycleResult MoveToRecycleBin(IntPtr owner, string path)
    {
        var operation = new ShFileOperationInfo
        {
            Owner = owner,
            Function = FoDelete,
            From = path + "\0", // the list must end with two nulls; the marshaller adds the second
            Flags = FofAllowUndo | FofNoConfirmation | FofWantNukeWarning | FofNoErrorUi | FofSilent,
        };

        var error = SHFileOperation(ref operation);
        if (operation.AnyOperationsAborted)
        {
            return RecycleResult.Declined;
        }

        return error == 0 ? RecycleResult.Recycled : RecycleResult.Failed(error);
    }

    private const uint FileSupportsHardLinks = 0x00400000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetVolumePathNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string fileName, char[] volumePathName, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetVolumeInformationW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string rootPathName, char[]? volumeName, uint volumeNameSize, out uint serialNumber, out uint maximumComponentLength, out uint fileSystemFlags, char[]? fileSystemName, uint fileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkNative(string fileName, string existingFileName, IntPtr securityAttributes);

    /// <summary>
    /// Returns the root of the volume holding the path (a drive, mounted folder or share) when that volume supports
    /// hard links, or null when it doesn't or can't be read. Two files can be hard-linked only if this matches.
    /// </summary>
    public static string? TryGetHardLinkVolume(string path)
    {
        var buffer = new char[Math.Max(path.Length + 2, 261)];
        if (!GetVolumePathName(path, buffer, (uint)buffer.Length))
        {
            return null;
        }

        var root = new string(buffer, 0, Array.IndexOf(buffer, '\0') is var end and >= 0 ? end : buffer.Length);
        if (!GetVolumeInformation(root, null, 0, out _, out _, out var flags, null, 0))
        {
            return null;
        }

        return (flags & FileSupportsHardLinks) != 0 ? root : null;
    }

    /// <summary>Creates <paramref name="linkPath"/> as a new hard link to <paramref name="existingPath"/>.</summary>
    public static void CreateHardLink(string linkPath, string existingPath)
    {
        if (!CreateHardLinkNative(linkPath, existingPath, IntPtr.Zero))
        {
            throw new System.IO.IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()).Message);
        }
    }

    /// <summary>
    /// Returns an id shared by every hard link to the same file, or null when the file has only one link
    /// (or the file system can't say).
    /// </summary>
    public static string? TryGetHardLinkId(SafeFileHandle file)
    {
        if (!GetFileInformationByHandle(file, out var information) || information.NumberOfLinks < 2)
        {
            return null;
        }

        // ReFS file ids are 128-bit; the 64-bit index above can collide there, so prefer the full id when available.
        if (GetFileInformationByHandleEx(file, FileIdInfoClass, out var fileId, (uint)Marshal.SizeOf<FileIdInformation>()))
        {
            return $"hardlink:{fileId.VolumeSerialNumber:X16}:{fileId.FileIdHigh:X16}{fileId.FileIdLow:X16}";
        }

        return $"hardlink:{information.VolumeSerialNumber:X8}:{information.FileIndexHigh:X8}{information.FileIndexLow:X8}";
    }
}

internal sealed record RecycleResult(bool Succeeded, bool WasDeclined, int Error)
{
    public static RecycleResult Recycled { get; } = new(true, false, 0);
    public static RecycleResult Declined { get; } = new(false, true, 0);
    public static RecycleResult Failed(int error) => new(false, false, error);
}
