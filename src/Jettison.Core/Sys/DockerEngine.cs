using System.IO.Pipes;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jettison.Core.Sys;

/// <summary>
/// The Docker Engine on this PC, through its named pipe. Not the docker command: that can be set to a server elsewhere.
/// Nothing is ever forced, so Docker itself refuses to remove what is in use.
/// </summary>
public sealed class DockerEngine(HttpMessageHandler? handler = null)
{
    private static readonly Version Newest = new(1, 44);   // the version this was written for
    private readonly HttpClient _http = new(handler ?? LocalPipe()) { BaseAddress = new Uri("http://docker/"), Timeout = Timeout.InfiniteTimeSpan };
    private string _version = "v" + Newest;

    private static SocketsHttpHandler LocalPipe() => new()
    {
        UseProxy = false,
        ConnectCallback = async (_, ct) =>
        {
            // Docker Desktop only makes the general pipe when it may, for example not when it is installed for one user.
            try { return await ConnectAsync("docker_engine", ct); }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { return await ConnectAsync("dockerDesktopLinuxEngine", ct); }
        },
    };

    private static async Task<Stream> ConnectAsync(string name, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(1000, ct); return pipe; }
        catch { await pipe.DisposeAsync(); throw; }
    }

    /// <summary>False if Docker is not installed or not running. It is never started.</summary>
    public bool IsRunning(CancellationToken ct)
    {
        try
        {
            using var response = Send(HttpMethod.Get, "_ping", ct);
            if (!response.IsSuccessStatusCode) return false;
            if (response.Headers.TryGetValues("Api-Version", out var values) && Version.TryParse(values.First(), out var version))
                _version = "v" + (version < Newest ? version : Newest);
            return true;
        }
        catch (IOException) { return false; }
    }

    public DockerUsage Usage(CancellationToken ct) =>
        Get("system/df?type=image&type=volume&type=build-cache", DockerJson.Default.DockerUsage, ct) ?? new(null, null, null);

    public DockerContainer[] Containers(CancellationToken ct) =>
        Get("containers/json?all=1&size=1", DockerJson.Default.DockerContainerArray, ct) ?? [];

    /// <summary>Null if it no longer exists.</summary>
    public DockerContainerDetails? Container(string id, CancellationToken ct) => Get($"containers/{id}/json", DockerJson.Default.DockerContainerDetails, ct);
    public DockerImage? Image(string name, CancellationToken ct) => Get($"images/{name}/json", DockerJson.Default.DockerImage, ct);
    public DockerVolume? Volume(string name, CancellationToken ct) => Get($"volumes/{name}", DockerJson.Default.DockerVolume, ct);

    public void RemoveContainer(string id, CancellationToken ct) => Delete($"containers/{id}", ct);
    public void RemoveImage(string name, CancellationToken ct) => Delete($"images/{name}", ct);
    public void RemoveVolume(string name, CancellationToken ct) => Delete($"volumes/{name}", ct);

    /// <summary>Removes the build cache that is not in use. Returns the number of bytes that this freed.</summary>
    public long PruneBuildCache(CancellationToken ct)
    {
        using var response = Send(HttpMethod.Post, $"{_version}/build/prune?all=true", ct, minutes: 30);
        return Read(response, DockerJson.Default.DockerPruned)?.SpaceReclaimed ?? 0;
    }

    private T? Get<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct) where T : class
    {
        using var response = Send(HttpMethod.Get, $"{_version}/{path}", ct);
        return response.StatusCode == HttpStatusCode.NotFound ? null : Read(response, type);
    }

    private void Delete(string path, CancellationToken ct)
    {
        using var response = Send(HttpMethod.Delete, $"{_version}/{path}", ct);
        if (response.StatusCode != HttpStatusCode.NotFound) Check(response);   // not found: already gone
    }

    private static T? Read<T>(HttpResponseMessage response, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        Check(response);
        try { return JsonSerializer.Deserialize(Text(response), type); }
        catch (JsonException ex) { throw new IOException("Docker gave an answer that Jettison does not understand", ex); }
    }

    private static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        string text = Text(response);
        try { text = JsonSerializer.Deserialize(text, DockerJson.Default.DockerError)?.Message ?? text; }
        catch (JsonException) { }
        throw new IOException($"Docker: {text.Trim()}");
    }

    private static string Text(HttpResponseMessage response) => response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

    /// <summary>Scanner and cleaner run on a background thread and are not async. Every failure becomes an IOException.</summary>
    private HttpResponseMessage Send(HttpMethod method, string path, CancellationToken ct, int minutes = 2)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(minutes));
        try
        {
            using var request = new HttpRequestMessage(method, path);
            return _http.SendAsync(request, limit.Token).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex) { throw new IOException("Docker is not running", ex); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException("Docker does not answer", ex); }
    }
}

public sealed record DockerUsage(DockerImage[]? Images, DockerVolume[]? Volumes, DockerBuildCache[]? BuildCache);

/// <summary><paramref name="Containers"/>, <paramref name="SharedSize"/>: only in the usage, -1 if not known.</summary>
public sealed record DockerImage(string Id, string[]? RepoTags, long Size, long SharedSize = -1, long Containers = -1);

public sealed record DockerVolume(string Name, string? CreatedAt, DockerVolumeUsage? UsageData);
public sealed record DockerVolumeUsage(long Size, long RefCount);
public sealed record DockerBuildCache(bool InUse, bool Shared, long Size);
public sealed record DockerContainer(string Id, string[]? Names, string Image, string ImageID, string State, long SizeRw);
public sealed record DockerContainerDetails(DateTime Created, DockerContainerState State);
public sealed record DockerContainerState(DateTime FinishedAt);
public sealed record DockerPruned(long SpaceReclaimed);
public sealed record DockerError([property: JsonPropertyName("message")] string? Message);

[JsonSerializable(typeof(DockerUsage))]
[JsonSerializable(typeof(DockerContainer[]))]
[JsonSerializable(typeof(DockerContainerDetails))]
[JsonSerializable(typeof(DockerPruned))]
[JsonSerializable(typeof(DockerError))]
internal sealed partial class DockerJson : JsonSerializerContext;
