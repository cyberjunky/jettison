using Jettison.Core.Sys;
using Microsoft.Win32;

namespace Jettison.Core.Tweaks;

public enum TweakGroup { Privacy, Ai, Taskbar, Explorer, System }

/// <summary>When a change can be seen.</summary>
public enum TweakEffect { Now, Explorer, App, SignIn, Restart }

public enum TweakState
{
    Off,
    /// <summary>Some of the values are set: by the user in Windows, by another program, or Windows changed one back.</summary>
    Partly,
    On,
}

/// <summary>
/// One registry value of a tweak. <paramref name="On"/> is an int (REG_DWORD) or a string (REG_SZ).
/// <paramref name="Default"/> is what Windows has by itself (null: no value). It is only used to switch off what
/// Jettison did not switch on; otherwise the value that was there before comes back.
/// <paramref name="OwnKeys"/>: how many keys, from the last one up, exist for this tweak only and go with the value.
/// </summary>
public sealed record TweakValue(RegistryHive Hive, string Key, string Name, object On, object? Default = null, int OwnKeys = 0)
{
    private const string UserPolicies = @"Software\Policies\";

    /// <summary>Windows lets only administrators write policies, also those of the user.</summary>
    public bool NeedsAdmin => Hive != RegistryHive.CurrentUser || Key.StartsWith(UserPolicies, StringComparison.OrdinalIgnoreCase);
    public bool IsPolicy => Key.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase);
    public string KeyName => CleanContext.KeyName(Hive, Key);
}

/// <summary>A setting of Windows that can be switched on and off again. Only registry values, so that it can always be undone.</summary>
public sealed record Tweak(string Id, TweakGroup Group, string Name, string Description, TweakEffect Effect, params TweakValue[] Values)
{
    /// <summary>The first build of Windows that has what this changes.</summary>
    public int MinBuild { get; init; }
    public bool NeedsAdmin => Values.Any(v => v.NeedsAdmin);
    public bool IsPolicy => Values.Any(v => v.IsPolicy);
}
