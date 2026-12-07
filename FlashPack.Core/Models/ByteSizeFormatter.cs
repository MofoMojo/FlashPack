namespace FlashPack.Core.Models;

public static class ByteSizeFormatter
{
    private static readonly string[] Suffixes = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Format(long bytes)
    {
        if (bytes < 0)
            return "-" + Format(-bytes);

        if (bytes == 0)
            return "0 B";

        double value = bytes;
        int idx = 0;
        while (value >= 1024.0 && idx < Suffixes.Length - 1)
        {
            value /= 1024.0;
            idx++;
        }

        return idx == 0
            ? $"{value:0} {Suffixes[idx]}"
            : $"{value:0.##} {Suffixes[idx]}";
    }
}
