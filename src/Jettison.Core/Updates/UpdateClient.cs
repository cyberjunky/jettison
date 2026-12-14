using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Jettison.Core.Cleaning;

namespace Jettison.Core.Updates;

public sealed record UpdateRelease(Version Version, string? SetupUrl);

/// <summary>Looks up the latest release on GitHub and gets its Setup program. Nothing about this computer is sent.</summary>
public static class UpdateClient
{
    private const string Repository = "cyberjunky/jettison", SetupName = "JettisonSetup.exe";
    public const string ReleasePage = $"https://github.com/{Repository}/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Jettison");   // the GitHub API refuses requests without one
        return http;
    }

    /// <summary>Null when nothing has been released yet.</summary>
    public static async Task<UpdateRelease?> FindLatestAsync(CancellationToken ct = default)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    internal static UpdateRelease Parse(string json)
    {
        var root = JsonNode.Parse(json)!;
        string? setup = root["assets"]!.AsArray().FirstOrDefault(a => (string?)a!["name"] == SetupName)?["browser_download_url"]?.GetValue<string>();
        return new UpdateRelease(Version.Parse(((string)root["tag_name"]!).TrimStart('v')), setup);
    }

    /// <summary>What changed after version <paramref name="from"/>, from the changelog of the release. Empty when it cannot be read.</summary>
    public static async Task<List<ChangelogEntry>> ChangesAsync(UpdateRelease release, Version from, CancellationToken ct = default)
    {
        try
        {
            string text = await Http.GetStringAsync($"https://raw.githubusercontent.com/{Repository}/v{release.Version}/CHANGELOG.md", ct);
            return Changelog.Between(Changelog.Parse(text), from, release.Version);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return []; }
    }

    /// <summary>
    /// Downloads Setup, checks that Jettison signed it, and starts it. Setup asks for administrator rights itself.
    /// The file is kept open from before the check until Setup runs, so nobody can replace it in between.
    /// </summary>
    public static async Task StartSetupAsync(UpdateRelease release, string dataFolder, bool elevated, CancellationToken ct = default)
    {
        if (release.SetupUrl is null) throw new InvalidDataException($"Release {release.Version} has no Setup program.");
        byte[] data = await Http.GetByteArrayAsync(release.SetupUrl, ct);
        // An administrator process only starts programs from a folder that other programs cannot write to.
        if (elevated) BackupStore.ProtectFolder(BackupStore.AdministratorFolder);
        string folder = Path.Combine(elevated ? BackupStore.AdministratorFolder : dataFolder, "update");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, SetupName);
        await File.WriteAllBytesAsync(file, data, ct);

        bool ours;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ours = CodeSignature.IsOurs(file);
            if (ours) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        if (ours) return;
        File.Delete(file);
        throw new InvalidDataException("The download is not signed by Jettison. Nothing was installed.");
    }
}
