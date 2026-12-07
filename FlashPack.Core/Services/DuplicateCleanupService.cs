using System.Runtime.InteropServices;

namespace FlashPack.Core.Services;

public sealed class DuplicateCleanupResult
{
    public int FilesDeleted { get; init; }
    public long BytesFreed { get; init; }
    public required IReadOnlyList<string> DeletedPaths { get; init; }
    public required IReadOnlyList<string> Errors { get; init; }
}

public sealed class DuplicateCleanupService
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

    public async Task<DuplicateCleanupResult> DeleteFilesAsync(
        IEnumerable<string> filePaths,
        bool sendToRecycleBin = true,
        CancellationToken cancellationToken = default)
    {
        var deletedPaths = new List<string>();
        var errors = new List<string>();
        long bytesFreed = 0;

        await Task.Run(() =>
        {
            foreach (string path in filePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (!File.Exists(path))
                        continue;

                    long size = new FileInfo(path).Length;

                    if (sendToRecycleBin && OperatingSystem.IsWindows())
                    {
                        MoveToRecycleBin(path);
                    }
                    else
                    {
                        // Clear read-only attribute if present so File.Delete succeeds
                        var attrs = File.GetAttributes(path);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);

                        File.Delete(path);
                    }

                    deletedPaths.Add(path);
                    bytesFreed += size;
                }
                catch (Exception ex)
                {
                    errors.Add($"{path}: {ex.Message}");
                }
            }
        }, cancellationToken);

        return new DuplicateCleanupResult
        {
            FilesDeleted = deletedPaths.Count,
            BytesFreed = bytesFreed,
            DeletedPaths = deletedPaths,
            Errors = errors
        };
    }

    private static void MoveToRecycleBin(string filePath)
    {
        string fullPath = Path.GetFullPath(filePath);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = fullPath + "\0\0",
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI)
        };

        int result = SHFileOperation(ref op);
        if (result != 0 || op.fAnyOperationsAborted)
        {
            throw new IOException($"Failed to move file to Recycle Bin (shell error code {result}).");
        }
    }
}
