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
