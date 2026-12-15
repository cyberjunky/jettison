namespace Jettison.Core.Sys;

/// <summary>
/// Tells disks of this PC from drive letters that only look like one. Google Drive and similar programs call their
/// drive a fixed disk and report the size of C:, and SUBST gives a folder a letter.
/// </summary>
public static unsafe class LocalDisk
{
    public static bool Is(DriveInfo drive) => drive.DriveType == DriveType.Fixed && drive.IsReady && !IsVirtual(Device(drive.Name[..2]));

    /// <summary>A disk is \Device\HarddiskVolume3. Programs that make up a drive get \Device\Volume{...}, and SUBST \??\C:\folder.</summary>
    internal static bool IsVirtual(string device) =>
        device.StartsWith(@"\Device\Volume{", StringComparison.OrdinalIgnoreCase) || device.StartsWith(@"\??\", StringComparison.Ordinal);

    private static string Device(string letter)
    {
        char* buffer = stackalloc char[1024];
        return Native.QueryDosDevice(letter, buffer, 1024) == 0 ? "" : new string(buffer);
    }
}
