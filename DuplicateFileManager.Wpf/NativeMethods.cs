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
