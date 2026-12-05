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

        return $"hardlink:{information.VolumeSerialNumber:X8}:{information.FileIndexHigh:X8}{information.FileIndexLow:X8}";
    }
}
