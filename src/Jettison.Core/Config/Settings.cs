using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jettison.Core.Config;

public enum FileBackupMode
{
    /// <summary>Back up everything except what Windows or an app makes again (temporary files, caches).</summary>
    Important,
    Everything,
    Nothing,
}

public sealed class Settings
{
    public FileBackupMode FileBackup { get; set; } = FileBackupMode.Important;
    public bool BackupRegistry { get; set; } = true;
    public int KeepBackupsDays { get; set; } = 30;

    /// <summary>Temporary files must be at least this old: a running program may still need newer ones.</summary>
    public int TempDays { get; set; } = 7;
    public int LogDays { get; set; } = 30;

    /// <summary>Ask GitHub every day whether there is a new version. Only tells; never installs.</summary>
    public bool CheckForUpdates { get; set; }

    /// <summary>Something was cleaned in Docker: its disk file can be made smaller as soon as Docker does not use it.</summary>
    public bool ShrinkDockerDisk { get; set; }

    /// <summary>Folders and files that are never touched.</summary>
    public List<string> Exclusions { get; set; } = [];

    /// <summary>Categories the user switched on or off, by id.</summary>
    public Dictionary<string, bool> Categories { get; set; } = [];
}

/// <summary>%LocalAppData%\Jettison: settings, history and logs of this user.</summary>
public sealed class AppData(string folder)
{
    public static string DefaultFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jettison");

    public string Folder { get; } = folder;
    public string LogsFolder => Path.Combine(Folder, "logs");
    private string SettingsFile => Path.Combine(Folder, "settings.json");
    private string HistoryFile => Path.Combine(Folder, "history.jsonl");

    public Settings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return new();
            var s = JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), CoreJson.Default.Settings) ?? new();
            s.TempDays = Math.Clamp(s.TempDays, 1, 365);
            s.LogDays = Math.Clamp(s.LogDays, 1, 3650);
            s.KeepBackupsDays = Math.Clamp(s.KeepBackupsDays, 1, 3650);
            s.Exclusions ??= [];
            s.Categories ??= [];
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void SaveSettings(Settings settings)
    {
        Directory.CreateDirectory(Folder);
        // Write next to it and swap, so a crash never leaves half a file.
        string temp = SettingsFile + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, CoreJson.Default.Settings));
        File.Move(temp, SettingsFile, overwrite: true);
    }

    public void AddHistory(RunRecord run)
    {
        Directory.CreateDirectory(Folder);
        File.AppendAllText(HistoryFile, JsonSerializer.Serialize(run, CoreJsonLines.Default.RunRecord) + "\n");
    }

    /// <summary>All cleanups and restores, newest first.</summary>
    public List<RunRecord> LoadHistory()
    {
        var runs = new List<RunRecord>();
        try
        {
            if (!File.Exists(HistoryFile)) return runs;
            foreach (string line in File.ReadLines(HistoryFile))
            {
                try
                {
                    if (JsonSerializer.Deserialize(line, CoreJsonLines.Default.RunRecord) is { } run) runs.Add(run);
                }
                catch (JsonException) { }   // a damaged line does not hide the others
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        runs.Reverse();
        return runs;
    }

    public void ClearHistory()
    {
        File.Delete(HistoryFile);
        if (!Directory.Exists(LogsFolder)) return;
        foreach (string log in Directory.EnumerateFiles(LogsFolder, "*.log")) File.Delete(log);
    }
}

/// <summary>One cleanup or restore in the history.</summary>
public sealed record RunRecord(DateTime Started, DateTime Finished, string Kind, int Removed, int Skipped, long BytesFreed,
    bool Cancelled, string? LogFile);

[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(Dictionary<string, Tweaks.SavedTweak>))]
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
internal sealed partial class CoreJson : JsonSerializerContext;

[JsonSerializable(typeof(RunRecord))]
internal sealed partial class CoreJsonLines : JsonSerializerContext;
