namespace Jettison.Core.Model;

public static class Format
{
    private static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB"];

    public static string Bytes(long value)
    {
        double v = value;
        int unit = 0;
        while (v >= 1024 && unit < Units.Length - 1) { v /= 1024; unit++; }
        return unit == 0 ? $"{value:N0} bytes" : $"{v:0.##} {Units[unit]}";
    }

    public static string Count(long n, string singular, string? plural = null) =>
        $"{n:N0} {(n == 1 ? singular : plural ?? singular + "s")}";
}
