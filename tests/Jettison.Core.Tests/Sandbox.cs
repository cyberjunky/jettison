using Jettison.Core.Cleaning;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Jettison.Core.Sys;
using Microsoft.Win32;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Jettison.Core.Tests;

/// <summary>A made-up PC in a temporary folder and below one registry key. The tests run the real scanners and cleaner on it.</summary>
internal sealed class Sandbox : IDisposable
{
    private const string Parent = @"Software\JettisonTests";
    private readonly string _key = $@"{Parent}\{Guid.NewGuid():N}";

    public Sandbox(bool elevated = true, DockerEngine? docker = null, DockerDesktop? dockerDesktop = null)
    {
        string folder = Path.Combine(Path.GetTempPath(), "JettisonTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Root = FileSystem.Resolve(folder)!;
        Context = CleanContext.ForSandbox(Path.Combine(Root, "pc"), _key, Settings, elevated, docker, dockerDesktop);
        foreach (string v in (string[])["TEMP", "LOCALAPPDATA", "APPDATA", "LOCALLOW", "PROGRAMDATA", "PROGRAMFILES", "PROGRAMFILES(X86)", "WINDIR", "STARTMENU", "DESKTOP"])
            Directory.CreateDirectory(Context[v]);
        Backups = BackupStore.ForFolder(Path.Combine(Root, "backups"));
        Data = new AppData(Path.Combine(Root, "data"));
    }

    public string Root { get; }
    public Settings Settings { get; } = new();
    public CleanContext Context { get; }
    public BackupStore Backups { get; }
    public AppData Data { get; }

    public string Path_(string variable, string relative) => Path.Combine(Context[variable], relative);

    public string File_(string variable, string relative, int ageDays = 100, string content = "data")
    {
        string path = Path_(variable, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        var time = DateTime.UtcNow.AddDays(-ageDays);
        File.SetCreationTimeUtc(path, time);
        File.SetLastWriteTimeUtc(path, time);
        return path;
    }

    public void AgeFolders(string folder, int days = 100)
    {
        foreach (string d in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).Append(folder))
        {
            Directory.SetCreationTimeUtc(d, DateTime.UtcNow.AddDays(-days));
            Directory.SetLastWriteTimeUtc(d, DateTime.UtcNow.AddDays(-days));
        }
    }

    public RegistryKey Key(RegistryHive hive, string path) => Registry.CurrentUser.CreateSubKey($@"{_key}\{hive}\{path}");

    public bool KeyExists(RegistryHive hive, string path)
    {
        using var k = Context.OpenKey(hive, path);
        return k is not null;
    }

    public Task<ScanResult> ScanAsync() => new Scanner(Context).ScanAsync(null, CancellationToken.None);

    public Task<CleanReport> CleanAsync(params IEnumerable<Finding> findings) =>
        new Cleaner(Context, Backups, Data).CleanAsync([.. findings], null, CancellationToken.None);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
