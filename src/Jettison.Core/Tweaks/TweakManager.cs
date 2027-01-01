using System.Text.Json;
using Jettison.Core.Config;
using Jettison.Core.Sys;
using Microsoft.Win32;

namespace Jettison.Core.Tweaks;

/// <summary>What one value was before a tweak changed it. Without <see cref="Text"/> and <see cref="Number"/> it did not exist.</summary>
public sealed record SavedValue(string Key, string Name, int? Number, string? Text, string? CreatedKey);

public sealed record SavedTweak(DateTime Applied, List<SavedValue> Values);

/// <summary>
/// Switches tweaks on and off. What a value was before is written to tweaks.json before the registry changes, and comes
/// back when the tweak is switched off. The file only says what data to put back: which values those are comes
/// from <see cref="TweakCatalog"/>, so a changed file cannot point an administrator at another part of the registry.
/// </summary>
public sealed class TweakManager(CleanContext context, string folder)
{
    private readonly string _file = Path.Combine(folder, "tweaks.json");

    public TweakState State(Tweak tweak)
    {
        int on = tweak.Values.Count(IsOn);
        return on == tweak.Values.Length ? TweakState.On : on > 0 ? TweakState.Partly : TweakState.Off;
    }

    /// <summary>The tweaks that Jettison switched on, and when.</summary>
    public IReadOnlyDictionary<string, SavedTweak> Saved() => Load();

    /// <summary>What a value is now: an int, a string, or null if it does not exist.</summary>
    public object? Current(TweakValue value)
    {
        using var key = context.OpenKey(value.Hive, value.Key);
        return Read(key, value.Name);
    }

    private bool IsOn(TweakValue value) => value.On.Equals(Current(value));

    public void Apply(Tweak tweak)
    {
        var all = Load();
        all.TryGetValue(tweak.Id, out var before);
        var saved = new List<SavedValue>();
        var changes = new List<(TweakValue Value, SavedValue Saved)>();
        foreach (var value in tweak.Values)
        {
            object? current = Current(value);
            if (value.On.Equals(current))
            {
                // Keep what is known from last time. Set by someone else: then there is nothing to put back.
                if (Find(before, value) is { } known) saved.Add(known);
                continue;
            }
            if (current is not (null or int or string))
                throw new IOException($"{value.Name} in {value.KeyName} has an unexpected type. Nothing was changed.");
            var was = new SavedValue(value.KeyName, value.Name, current as int?, current as string, FirstMissingKey(value));
            saved.Add(was);
            changes.Add((value, was));
        }
        if (changes.Count == 0) return;

        all[tweak.Id] = new SavedTweak(DateTime.Now, saved);
        Save(all);
        int done = 0;
        try
        {
            foreach (var (value, _) in changes)
            {
                done++;   // also one that fails halfway: its key can exist already
                using var key = context.CreateKey(value.Hive, value.Key);
                key.SetValue(value.Name, value.On, value.On is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            }
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            // All or nothing.
            bool clean = true;
            foreach (var (value, was) in changes.Take(done))
                try { PutBack(value, was); } catch (Exception e) when (IsRegistryError(e)) { clean = false; }
            if (clean)
            {
                if (before is null) all.Remove(tweak.Id); else all[tweak.Id] = before;
                Save(all);
            }
            throw new IOException($"Windows did not allow this change. {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Puts back what was there before. A value that was changed again since then, for example in Windows Settings, stays.
    /// A tweak that Jettison did not switch on gets the defaults of Windows.
    /// </summary>
    public void Undo(Tweak tweak)
    {
        var all = Load();
        bool known = all.TryGetValue(tweak.Id, out var saved);
        try
        {
            foreach (var value in tweak.Values.Where(IsOn))
            {
                if (Find(saved, value) is { } was) PutBack(value, was);
                else if (!known) PutDefault(value);
            }
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            throw new IOException($"Windows did not allow this change. {ex.Message}", ex);   // the record stays, so it can be tried again
        }
        if (all.Remove(tweak.Id)) Save(all);
    }

    private static bool IsRegistryError(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private static SavedValue? Find(SavedTweak? saved, TweakValue value) =>
        saved?.Values.Find(s => s.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase) && s.Key.Equals(value.KeyName, StringComparison.OrdinalIgnoreCase));

    private static object? Read(RegistryKey? key, string name) => key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

    private void PutBack(TweakValue value, SavedValue was)
    {
        Set(value, was.Number is { } number ? number : was.Text);
        if (was.CreatedKey is null) return;
        // Only keys from this value up to the one that was made for it.
        for (string? key = value.Key; key is not null && key.Length >= was.CreatedKey.Length; key = Parent(key))
            if (!RemoveIfEmpty(value.Hive, key)) return;
    }

    private void PutDefault(TweakValue value)
    {
        Set(value, value.Default);
        string? key = value.Key;
        for (int i = 0; i < value.OwnKeys && key is not null; i++, key = Parent(key))
            if (!RemoveIfEmpty(value.Hive, key)) return;
    }

    private void Set(TweakValue value, object? data)
    {
        if (data is null)
        {
            using var existing = context.OpenKey(value.Hive, value.Key);
            if (Read(existing, value.Name) is null) return;
        }
        using var key = context.CreateKey(value.Hive, value.Key);
        if (data is null) key.DeleteValue(value.Name, throwOnMissingValue: false);
        else key.SetValue(value.Name, data, data is int ? RegistryValueKind.DWord : RegistryValueKind.String);
    }

    private bool RemoveIfEmpty(RegistryHive hive, string path)
    {
        using (var key = context.OpenKey(hive, path))
        {
            if (key is null) return true;
            if (key.ValueCount > 0 || key.SubKeyCount > 0) return false;
        }
        if (Parent(path) is not { } parentPath) return false;
        using var parent = context.CreateKey(hive, parentPath);
        parent.DeleteSubKey(path[(parentPath.Length + 1)..], throwOnMissingSubKey: false);
        return true;
    }

    private string? FirstMissingKey(TweakValue value)
    {
        string? missing = null;
        for (string? key = value.Key; key is not null; key = Parent(key))
        {
            using var k = context.OpenKey(value.Hive, key);
            if (k is not null) break;
            missing = key;
        }
        return missing;
    }

    private static string? Parent(string key) => key.LastIndexOf('\\') is > 0 and var i ? key[..i] : null;

    private Dictionary<string, SavedTweak> Load()
    {
        // A file that cannot be read stops the change: without it, the earlier values would be lost.
        if (!File.Exists(_file)) return [];
        try { return JsonSerializer.Deserialize(File.ReadAllText(_file), CoreJson.Default.DictionaryStringSavedTweak) ?? []; }
        catch (JsonException ex) { throw new IOException($"The earlier settings in {_file} cannot be read. {ex.Message}", ex); }
    }

    private void Save(Dictionary<string, SavedTweak> all)
    {
        Directory.CreateDirectory(folder);
        string temp = _file + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(all, CoreJson.Default.DictionaryStringSavedTweak));
        File.Move(temp, _file, overwrite: true);
    }
}
