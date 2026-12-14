using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jettison.Core.Updates;

/// <summary>What the app remembers about versions, in updates.json in the user's data folder.</summary>
public sealed class UpdateState
{
    /// <summary>The version that ran last; a newer one shows what changed since.</summary>
    public string? LastVersion { get; set; }
    /// <summary>The latest release found by the last check.</summary>
    public string? Latest { get; set; }
    public DateTime? LastCheck { get; set; }
    /// <summary>The release whose message on Home was closed.</summary>
    public string? Dismissed { get; set; }

    private static string FileIn(string folder) => Path.Combine(folder, "updates.json");

    public static UpdateState Load(string folder)
    {
        try { return JsonSerializer.Deserialize(File.ReadAllBytes(FileIn(folder)), UpdateJson.Default.UpdateState) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public bool Save(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(FileIn(folder), JsonSerializer.SerializeToUtf8Bytes(this, UpdateJson.Default.UpdateState));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static Version? ToVersion(string? text) => Version.TryParse(text, out var v) ? v : null;
}

[JsonSerializable(typeof(UpdateState))]
internal sealed partial class UpdateJson : JsonSerializerContext;
