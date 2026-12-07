using System.Runtime.InteropServices;

namespace FlashPack.Core.Services;

public sealed record DriveSpaceInfo(long FreeBytesAvailable, long TotalBytes, string DriveLabel);

public sealed class DriveSpaceService
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailable,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    public DriveSpaceInfo? GetSpaceInfo(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            string fullPath = Path.GetFullPath(path);
            string? probePath = FindExistingAncestor(fullPath);
            if (string.IsNullOrEmpty(probePath))
                return null;

            if (OperatingSystem.IsWindows() &&
                GetDiskFreeSpaceEx(probePath, out ulong freeAvailable, out ulong totalBytes, out _))
            {
                string root = Path.GetPathRoot(fullPath) ?? probePath;
                return new DriveSpaceInfo(
                    (long)Math.Min(freeAvailable, (ulong)long.MaxValue),
                    (long)Math.Min(totalBytes, (ulong)long.MaxValue),
                    root);
            }

            string? driveRoot = Path.GetPathRoot(probePath);
            if (string.IsNullOrEmpty(driveRoot))
                return null;

            var driveInfo = new DriveInfo(driveRoot);
            if (!driveInfo.IsReady)
                return null;

            return new DriveSpaceInfo(driveInfo.AvailableFreeSpace, driveInfo.TotalSize, driveInfo.Name);
        }
        catch
        {
            return null;
        }
    }

    private static string? FindExistingAncestor(string path)
    {
        string? current = path;
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current))
                return current;

            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }

        string? root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && Directory.Exists(root) ? root : null;
    }
}
