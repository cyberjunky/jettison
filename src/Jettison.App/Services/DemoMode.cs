#if DEBUG
using System.Globalization;
using Jettison.Core.Config;
using Jettison.Core.Sys;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Jettison.App.Services;

/// <summary>
/// Development only (Debug builds, <c>--demo &lt;folder&gt;</c>): a made-up PC in a folder and below one registry key.
/// The real scanners and cleaner run on it, so everything can be tried without touching the real system.
/// </summary>
public static partial class DemoMode
{
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle file, uint code, nint input, uint inputSize, nint output, uint outputSize, out uint returned, nint overlapped);

    private const string Key = @"Software\JettisonDemo";

    public static CleanContext Context(string folder, Settings settings) => CleanContext.ForSandbox(Path.Combine(folder, "pc"), Key, settings);

    public static void RemoveRegistry() => Registry.CurrentUser.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);

    public static void Prepare(string folder)
    {
        // English formatting, whatever this PC uses: the screenshots go into an English README.
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = english;

        RemoveRegistry();
        Directory.CreateDirectory(folder);
        var c = Context(folder, new Settings());
        var random = new Random(7);

        void Make(string variable, string relative, int kilobytes, int days = 90)
        {
            string path = Path.Combine(c[variable], relative);
            if (File.Exists(path)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var f = File.Create(path))
            {
                DeviceIoControl(f.SafeFileHandle, 0x900C4, 0, 0, 0, 0, out _, 0);   // FSCTL_SET_SPARSE: no real disk space
                f.SetLength(kilobytes * 1024L);
            }
            var time = DateTime.UtcNow.AddDays(-days).AddMinutes(random.Next(600));
            File.SetCreationTimeUtc(path, time);
            File.SetLastWriteTimeUtc(path, time);
        }

        for (int i = 0; i < 140; i++) Make("TEMP", $@"{(i % 3 == 0 ? "vs-install" : "update")}\{i:x4}.tmp", random.Next(100, 2400));
        for (int i = 0; i < 20; i++) Make("WINDIR", $@"Temp\MpCmdRun-{i}.log", random.Next(50, 900));
        for (int i = 0; i < 12; i++) Make("WINDIR", $@"SoftwareDistribution\Download\{i:x8}\update.cab", random.Next(2000, 9000), 25);
        for (int i = 0; i < 9; i++) Make("WINDIR", $@"Logs\CBS\CbsPersist_{i}.cab", random.Next(500, 1500), 60);
        for (int i = 0; i < 6; i++) Make("LOCALAPPDATA", $@"Microsoft\Windows\Explorer\thumbcache_{16 << i}.db", 1024 << Math.Min(i, 4));
        for (int i = 0; i < 80; i++) Make("LOCALAPPDATA", $@"Microsoft\Edge\User Data\Default\Cache\Cache_Data\f_{i:x6}", random.Next(100, 1200));
        for (int i = 0; i < 60; i++) Make("LOCALAPPDATA", $@"Google\Chrome\User Data\{(i % 3 == 0 ? "Profile 1" : "Default")}\Code Cache\js\{i:x6}", random.Next(50, 900));
        foreach (string app in (string[])["Discord", "Slack", "Code"])
            for (int i = 0; i < 15; i++) Make("APPDATA", $@"{app}\Cache\Cache_Data\f_{i:x6}", random.Next(100, 2500));
        for (int i = 0; i < 8; i++) Make("APPDATA", $@"Slack\logs\2026-0{i + 1}-12.log", random.Next(100, 900));
        for (int i = 0; i < 3; i++) Make("LOCALAPPDATA", $@"CrashDumps\photoviewer.exe.{i}.dmp", 6000);
        for (int i = 0; i < 25; i++) Make("LOCALAPPDATA", $@"npm-cache\_cacache\content-v2\{i:x4}", random.Next(300, 2500));
        Make("LOCALAPPDATA", @"Contoso Notes-updater\pending\setup.exe", 32000);

        Make("USERPROFILE", @"Videos\Holiday 2025.mp4", 3_400_000, 300);
        Make("USERPROFILE", @"Videos\Drone\coast.mov", 1_900_000, 200);
        Make("USERPROFILE", @"Downloads\linux-desktop.iso", 2_700_000, 40);
        Make("USERPROFILE", @"Documents\Archive\projects.zip", 820_000, 500);
        Make("LOCALAPPDATA", @"Contoso Games\world.pak", 5_200_000, 60);
        foreach (string copy in (string[])[@"Pictures\2024\IMG_2041.raw", @"Pictures\Best of\IMG_2041.raw", @"Downloads\IMG_2041 (1).raw"])
            Make("USERPROFILE", copy, 48_000, random.Next(30, 600));
        foreach (string copy in (string[])[@"Downloads\manual.pdf", @"Documents\manual.pdf"]) Make("USERPROFILE", copy, 21_000, random.Next(30, 600));

        Make("PROGRAMFILES", @"Fabrikam Photo Studio\plugins\filters.dat", 18000, 400);
        Make("PROGRAMFILES", @"Fabrikam Photo Studio\readme.txt", 12, 400);
        Make("PROGRAMFILES", @"Contoso Notes\notes.exe", 900);
        Make("PROGRAMFILES(X86)", @"OldScan Utility\scan.exe", 4200, 900);
        Make("APPDATA", @"Northwind Trader\settings.json", 40, 300);
        Make("LOCALAPPDATA", @"Fabrikam\previews.db", 26000, 400);
        Directory.CreateDirectory(Path.Combine(c["LOCALAPPDATA"], "Wingtip"));
        Directory.SetCreationTimeUtc(Path.Combine(c["LOCALAPPDATA"], "Wingtip"), DateTime.UtcNow.AddDays(-200));
        Directory.CreateDirectory(c["DESKTOP"]);
        Directory.CreateDirectory(Path.Combine(c["STARTMENU"], "Programs"));
        Shortcut.Create(Path.Combine(c["DESKTOP"], "Fabrikam Photo Studio.lnk"), Path.Combine(c["PROGRAMFILES"], @"Fabrikam Photo Studio\studio.exe"));
        Shortcut.Create(Path.Combine(c["STARTMENU"], @"Programs\Contoso Notes.lnk"), Path.Combine(c["PROGRAMFILES"], @"Contoso Notes\notes.exe"));

        string gone = Path.Combine(c["PROGRAMFILES"], @"Fabrikam Photo Studio\studio.exe"), alive = Path.Combine(c["PROGRAMFILES"], @"Contoso Notes\notes.exe");
        void Value(RegistryHive hive, string key, string name, string data)
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"{Key}\{hive}\{key}");
            k.SetValue(name, data);
        }
        const string cv = @"Software\Microsoft\Windows\CurrentVersion";
        Value(RegistryHive.LocalMachine, cv + @"\Uninstall\Fabrikam", "DisplayName", "Fabrikam Photo Studio 4");
        Value(RegistryHive.LocalMachine, cv + @"\Uninstall\Fabrikam", "UninstallString", $"\"{gone}\" /uninstall");
        Value(RegistryHive.LocalMachine, cv + @"\Uninstall\Contoso", "DisplayName", "Contoso Notes");
        Value(RegistryHive.LocalMachine, cv + @"\Uninstall\Contoso", "UninstallString", $"\"{alive}\" /uninstall");
        Value(RegistryHive.CurrentUser, cv + @"\Run", "Fabrikam Updater", $"\"{gone}\" --background");
        Value(RegistryHive.LocalMachine, cv + @"\App Paths\studio.exe", "", gone);
        Value(RegistryHive.CurrentUser, @"Software\Classes\Applications\studio.exe\shell\open\command", "", $"\"{gone}\" \"%1\"");
        Value(RegistryHive.CurrentUser, @"Software\Classes\Directory\shell\Import with Fabrikam\command", "", $"\"{gone}\" \"%1\"");
        for (int i = 1; i <= 14; i++)
            Value(RegistryHive.CurrentUser, @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache",
                Path.Combine(c["USERPROFILE"], $@"Downloads\setup-{i}.exe.FriendlyAppName"), $"Setup {i}");
        for (int i = 1; i <= 5; i++)
            Value(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules",
                $"{{1B70AEA3-C1D8-4DFE-B763-0000000000{i:00}}}", $"v2.31|Action=Allow|Active=TRUE|Dir=In|App={gone}|Name=Fabrikam|");
    }
}
#endif
