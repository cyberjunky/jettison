namespace Jettison.Core.Sys;

/// <summary>Finds out whether the file that a registry value refers to still exists.</summary>
public sealed class TargetFinder(CleanContext context)
{
    private static readonly string[] Extensions =
        [".exe", ".dll", ".com", ".bat", ".cmd", ".ocx", ".scr", ".cpl", ".ax", ".sys", ".ico", ".vbs", ".ps1", ".msc", ".tlb", ".lnk"];

    private readonly Dictionary<string, Presence> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The path that is missing, or null if it exists or if that cannot be said for certain.</summary>
    public string? Missing(string? reference)
    {
        var (path, presence) = Find(reference);
        return presence == Presence.Missing ? path : null;
    }

    /// <summary>The existing file or folder in a command line or path, or null.</summary>
    public string? Existing(string? reference)
    {
        var (path, presence) = Find(reference);
        return presence == Presence.Exists ? path : null;
    }

    /// <summary>For a value that holds exactly one path, without arguments.</summary>
    public string? MissingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = context.Expand(path.Trim().Trim('"'));
        return Check(path) == Presence.Missing ? path : null;
    }

    private (string Path, Presence Presence) Find(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return ("", Presence.Unknown);
        string s = context.Expand(reference.Trim().TrimStart('@'));
        if (s.StartsWith(@"\??\", StringComparison.Ordinal) || s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s[4..];
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(context.Windows, s[12..]);

        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            string quoted = end > 0 ? s[1..end] : s[1..];
            return (quoted, Check(quoted));
        }

        // Without quotes a space can be part of the path or the start of the arguments: C:\Program Files\App\app.exe /s.
        // Try every possible end. If one of them exists, that is it.
        s = StripIconIndex(s);
        string? best = null;
        bool uncertain = false;
        for (int end = s.IndexOf(' '); ; end = s.IndexOf(' ', end + 1))
        {
            string candidate = end < 0 ? s : s[..end];
            switch (Check(candidate))
            {
                case Presence.Exists when end < 0 || !Directory.Exists(candidate): return (candidate, Presence.Exists);
                case Presence.Exists: break;   // "C:\Program" may be a folder by accident
                case Presence.Missing:
                    if (Check(candidate + ".exe") == Presence.Exists) return (candidate + ".exe", Presence.Exists);
                    if (best is null && (end < 0 || Extensions.Contains(Path.GetExtension(candidate), StringComparer.OrdinalIgnoreCase))) best = candidate;
                    break;
                default: uncertain = true; break;
            }
            if (end < 0) break;
        }
        // Arguments can contain characters that make the longer candidates invalid; the program itself was still checked.
        return best is null || (uncertain && !Extensions.Contains(Path.GetExtension(best), StringComparer.OrdinalIgnoreCase))
            ? ("", Presence.Unknown) : (best, Presence.Missing);
    }

    private static string StripIconIndex(string s)
    {
        int comma = s.LastIndexOf(',');
        return comma > 3 && int.TryParse(s.AsSpan(comma + 1), out _) ? s[..comma] : s;
    }

    private Presence Check(string path)
    {
        if (path.Contains('%') || path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return Presence.Unknown;
        lock (_cache) if (_cache.TryGetValue(path, out var known)) return known;

        var result = FileSystem.Check(path);
        if (result == Presence.Missing)
        {
            // Windows registers many optional parts of itself that are not installed, and 32-bit programs write
            // System32 for SysWOW64. What is missing inside Windows is none of our business.
            if (PathGuard.IsInsideOrSame(path, context.Windows)) result = Presence.Unknown;
            // 32-bit and 64-bit programs fill in %ProgramFiles% differently, so look in both.
            else if (PathGuard.IsInside(path, context["PROGRAMFILES"])) result = InOther(path, "PROGRAMFILES", "PROGRAMFILES(X86)");
            else if (PathGuard.IsInside(path, context["PROGRAMFILES(X86)"])) result = InOther(path, "PROGRAMFILES(X86)", "PROGRAMFILES");
        }
        lock (_cache) _cache[path] = result;
        return result;
    }

    private Presence InOther(string path, string from, string to) =>
        context[to].Length == 0 ? Presence.Missing : FileSystem.Check(Path.Combine(context[to], path[(context[from].Length + 1)..]));
}
