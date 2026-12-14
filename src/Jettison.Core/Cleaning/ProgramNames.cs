namespace Jettison.Core.Cleaning;

/// <summary>The names people know for process names.</summary>
public static class ProgramNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Microsoft Edge", ["chrome"] = "Google Chrome", ["brave"] = "Brave", ["vivaldi"] = "Vivaldi", ["opera"] = "Opera",
        ["firefox"] = "Firefox", ["Code"] = "Visual Studio Code", ["devenv"] = "Visual Studio", ["steam"] = "Steam",
        ["EpicGamesLauncher"] = "Epic Games Launcher", ["AfterFX"] = "Adobe After Effects", ["java"] = "Java",
    };

    public static string Friendly(string process) =>
        Known.TryGetValue(process, out var name) ? name : process.Length > 0 ? char.ToUpperInvariant(process[0]) + process[1..] : process;

    /// <summary>"A", "A and B" or "A, B and C".</summary>
    public static string Join(IEnumerable<string> processes)
    {
        var names = processes.Select(Friendly).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        return names.Count <= 1 ? names.FirstOrDefault() ?? "" : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
    }
}
