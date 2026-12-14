using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Cleaning;

/// <summary>One finding in a backup: a .zip with files, or a .reg file.</summary>
public sealed record BackupItem(string Title, string CategoryId, string Location, string Archive, long Size, int Count)
{
    /// <summary>Folders to make again, also the ones that were empty.</summary>
    public List<string> Directories { get; init; } = [];
    [JsonIgnore] public bool IsRegistry => Archive.EndsWith(".reg", StringComparison.OrdinalIgnoreCase);
}

public sealed record BackupManifest(string Id, DateTime Created, List<BackupItem> Items)
{
    public DateTime? Restored { get; set; }
}

/// <summary>A backup on disk.</summary>
public sealed record Backup(string Folder, BackupManifest Manifest, long SizeOnDisk, bool CanRestore);

public sealed record RestoreReport(int Restored, int Kept, List<string> Problems);

/// <summary>
/// Backups of what was removed: one folder per cleanup, with a manifest, .zip files and .reg files.
/// <para>
/// There are two stores. Cleanups without administrator rights use the user's own folder. Cleanups as administrator use
/// a folder in ProgramData that only administrators can write: restoring from it puts files and registry keys in
/// system locations, so nobody else may be able to change what is in there. For the same reason an administrator
/// process never restores from the user's store.
/// </para>
/// </summary>
public sealed class BackupStore
{
    private const string ManifestName = "backup.json";
    private readonly string _folder;
    private readonly string? _userFolder;
    private readonly bool _protect;

    private BackupStore(string folder, string? userFolder, bool protect) => (_folder, _userFolder, _protect) = (folder, userFolder, protect);

    public static string UserFolder { get; } = Path.Combine(Config.AppData.DefaultFolder, "Backups");
    public static string AdministratorFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Jettison");

    public static BackupStore ForThisPc(bool elevated) =>
        elevated ? new(Path.Combine(AdministratorFolder, "Backups"), UserFolder, true) : new(UserFolder, null, false);

    public static BackupStore ForFolder(string folder) => new(folder, null, false);

    public string Folder => _folder;

    // ------------------------------------------------------------------ making

    /// <summary>Starts a backup. Items are added one by one; each is complete on disk before its originals are removed.</summary>
    public BackupWriter Create(DateTime now)
    {
        PrepareFolder();
        string id = now.ToString("yyyyMMdd-HHmmss");
        string folder = Path.Combine(_folder, id);
        for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(_folder, $"{id}-{n}");
        Directory.CreateDirectory(folder);
        return new BackupWriter(folder, new BackupManifest(Path.GetFileName(folder), now, []));
    }

    private void PrepareFolder()
    {
        if (_protect) ProtectFolder(AdministratorFolder);
        Directory.CreateDirectory(_folder);
    }

    /// <summary>
    /// Any user can create folders in ProgramData, so the folder may already have been made by someone else. Only use it if
    /// it is a real folder, owned by administrators, that nobody else can write to.
    /// </summary>
    internal static void ProtectFolder(string path)
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var info = new DirectoryInfo(path);
        if (!info.Exists)
        {
            var security = new DirectorySecurity();
            security.SetOwner(admins);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { admins, system })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            info.Create(security);
            info.Refresh();
        }
        if (!IsProtected(info))
            throw new UnauthorizedAccessException($"The folder {path} was not made by Jettison, or other users can change it. Remove or rename it and try again.");
    }

    private static bool IsProtected(DirectoryInfo folder)
    {
        static bool Trusted(IdentityReference? id) =>
            id is SecurityIdentifier sid && (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid));
        try
        {
            if (!folder.Exists || FileSystem.IsLink(folder)) return false;
            var security = folder.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            return Trusted(security.GetOwner(typeof(SecurityIdentifier))) && security.AreAccessRulesProtected
                && security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .All(r => r.AccessControlType != AccessControlType.Allow || Trusted(r.IdentityReference));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ------------------------------------------------------------------ reading

    /// <summary>All backups this process can see, newest first.</summary>
    public List<Backup> List()
    {
        var found = new List<Backup>();
        if (!_protect || IsProtected(new DirectoryInfo(AdministratorFolder))) Read(_folder, canRestore: true);
        if (_userFolder is not null) Read(_userFolder, canRestore: false);
        return [.. found.OrderByDescending(b => b.Manifest.Created)];

        void Read(string store, bool canRestore)
        {
            foreach (var folder in FileSystem.Folders(store))
                try
                {
                    string file = Path.Combine(folder.FullName, ManifestName);
                    if (!File.Exists(file)) continue;
                    if (JsonSerializer.Deserialize(File.ReadAllText(file), BackupJson.Default.BackupManifest) is not { Items: not null } manifest) continue;
                    found.Add(new Backup(folder.FullName, manifest, FileSystem.Children(folder.FullName).OfType<FileInfo>().Sum(f => f.Length), canRestore));
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }   // not a (complete) backup
        }
    }

    // ------------------------------------------------------------------ restoring

    /// <summary>Puts everything back. Files that exist again are kept as they are.</summary>
    public async Task<RestoreReport> RestoreAsync(Backup backup, IReadOnlyList<BackupItem> items, IProgress<string>? progress, CancellationToken ct)
    {
        if (!backup.CanRestore) throw new InvalidOperationException("This backup was made without administrator rights and can only be restored without them.");
        int restored = 0, kept = 0;
        var problems = new List<string>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(item.Title);
            try
            {
                if (Path.GetFileName(item.Archive) != item.Archive) throw new InvalidDataException("The backup is damaged.");
                string archive = Path.Combine(backup.Folder, item.Archive);
                if (item.IsRegistry) { await RegFile.ImportAsync(archive); restored++; }
                else await Task.Run(() => RestoreFiles(archive, item, ref restored, ref kept, problems, ct), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { problems.Add($"{item.Title}: {ex.Message}"); }
        }
        if (problems.Count == 0 && items.Count == backup.Manifest.Items.Count)
        {
            backup.Manifest.Restored = DateTime.Now;
            BackupWriter.Save(backup.Folder, backup.Manifest);
        }
        return new RestoreReport(restored, kept, problems);
    }

    private static void RestoreFiles(string archive, BackupItem item, ref int restored, ref int kept, List<string> problems, CancellationToken ct)
    {
        foreach (string folder in item.Directories.OrderBy(d => d.Length)) Directory.CreateDirectory(folder);
        if (item.Count == 0) return;
        using var zip = ZipFile.OpenRead(archive);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string path = BackupWriter.PathOf(entry.FullName);
            try
            {
                if (File.Exists(path)) { kept++; continue; }
                string folder = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(folder);
                // A folder that became a link in the meantime would send the file somewhere else.
                if (!string.Equals(FileSystem.Resolve(folder), folder, StringComparison.OrdinalIgnoreCase)) { problems.Add($"{path}: its folder is now a link"); continue; }
                entry.ExtractToFile(path, overwrite: false);
                restored++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{path}: {ex.Message}"); }
        }
    }

    // ------------------------------------------------------------------ removing

    public void Delete(Backup backup) => Directory.Delete(backup.Folder, recursive: true);

    /// <summary>Removes backups that are older than the user wants to keep them. Returns how many.</summary>
    public int RemoveOlderThan(int days)
    {
        int removed = 0;
        static bool Empty(Backup b) => b.Manifest.Items.All(i => !i.IsRegistry && i.Count == 0 && i.Directories.Count == 0);
        foreach (var backup in List().Where(b => b.CanRestore && (Empty(b) || b.Manifest.Created < DateTime.Now.AddDays(-days))))
            try { Delete(backup); removed++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // next time
        return removed;
    }
}

public sealed class BackupWriter(string folder, BackupManifest manifest)
{
    public string Folder { get; } = folder;
    public BackupManifest Manifest { get; } = manifest;

    internal static string EntryName(string path) => path[0] + path[2..].Replace('\\', '/');   // C:\Users\x -> C/Users/x

    internal static string PathOf(string entryName)
    {
        string path = entryName[..1] + ":" + entryName[1..].Replace('/', '\\');
        if (entryName.Length < 3 || entryName[1] != '/' || !char.IsAsciiLetter(entryName[0]) || Path.GetFullPath(path) != path)
            throw new InvalidDataException("The backup is damaged.");
        return path;
    }

    /// <summary>
    /// Copies the files into a .zip. Returns the files that are safely in it: the rest was in use or changed, and stays.
    /// </summary>
    public List<FileEntry> AddFiles(Finding finding, IReadOnlyList<FileEntry> files, IReadOnlyList<string> directories,
        Action<FileEntry, RemoveResult> problem, Action<FileEntry>? progress, CancellationToken ct)
    {
        string name = $"{Manifest.Items.Count + 1:0000}.zip", path = Path.Combine(Folder, name);
        var saved = new List<FileEntry>();
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    using var source = FileSystem.OpenForBackup(file, out var result);
                    if (source is null) { problem(file, result); continue; }
                    var entry = zip.CreateEntry(EntryName(file.Path), CompressionLevel.Optimal);
                    var written = new DateTime(file.LastWriteUtcTicks, DateTimeKind.Utc).ToLocalTime();
                    if (written.Year is >= 1980 and <= 2107) entry.LastWriteTime = written;
                    using (var target = entry.Open()) source.CopyTo(target);
                    saved.Add(file);
                    progress?.Invoke(file);
                }
            if (saved.Count == 0 && files.Count > 0) { File.Delete(path); return saved; }   // all in use: nothing to restore later
            // Be sure that it can be read again before anything is removed.
            using (var check = ZipFile.OpenRead(path))
                if (check.Entries.Count != saved.Count) throw new InvalidDataException("The backup could not be read back.");
            Add(new BackupItem(finding.Title, finding.CategoryId, finding.Location, name, saved.Sum(f => f.Size), saved.Count) { Directories = [.. directories] });
        }
        catch
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return saved;
    }

    public void AddRegistry(Finding finding, string content)
    {
        string name = $"{Manifest.Items.Count + 1:0000}.reg";
        RegFile.Save(Path.Combine(Folder, name), content);
        Add(new BackupItem(finding.Title, finding.CategoryId, finding.Location, name, content.Length * 2L, 1));
    }

    private void Add(BackupItem item)
    {
        Manifest.Items.Add(item);
        Save(Folder, Manifest);   // after every item, so a crash loses nothing
    }

    internal static void Save(string folder, BackupManifest manifest)
    {
        string file = Path.Combine(folder, "backup.json");
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(manifest, BackupJson.Default.BackupManifest));
        File.Move(file + ".new", file, overwrite: true);
    }

    /// <summary>Removes the folder if nothing was backed up.</summary>
    public void Finish()
    {
        if (Manifest.Items.Count > 0) return;
        try { Directory.Delete(Folder, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSerializable(typeof(BackupManifest))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class BackupJson : JsonSerializerContext;
