using System.Globalization;

namespace NextTransfer.App.Services;

public static class Format
{
    private static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB"];

    public static string Size(long bytes)
    {
        if (bytes < 1024)
            return bytes == 1 ? "1 byte" : $"{bytes.ToString("N0", CultureInfo.CurrentCulture)} bytes";
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value.ToString(value < 10 ? "0.0" : "0", CultureInfo.CurrentCulture)} {Units[unit]}";
    }

    public static string Rate(double bytesPerSecond) => $"{Size((long)bytesPerSecond)}/s";

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
