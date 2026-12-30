using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace DeviceRepo.Updater;

/// <summary>The few things that the update helper does with Docker. Containers and images are the JSON that Docker gives.</summary>
public interface IDocker
{
    /// <summary>The containers of a service, without those of "docker compose run".</summary>
    Task<List<string>> FindAsync(string project, string service);
    /// <summary>Returns null if there is no such container.</summary>
    Task<JsonObject?> ContainerAsync(string idOrName);
    Task<JsonObject?> ImageAsync(string idOrName);
    Task LoadAsync(string file);
    Task TagAsync(string image, string name, string tag);
    Task RemoveImageAsync(string idOrName);
    Task StopAsync(string id);
    Task StartAsync(string id);
    Task RenameAsync(string id, string name);
    Task<string> CreateAsync(string name, JsonObject body);
    Task RemoveAsync(string id);
    Task<string> LogsAsync(string id);
}

public sealed class DockerException(string message) : Exception(message);

/// <summary>Talks to Docker through its socket.</summary>
public sealed class Docker : IDocker, IDisposable
{
    private readonly HttpClient _http;

    public Docker(string socket)
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, ct) =>
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try { await s.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct); return new NetworkStream(s, ownsSocket: true); }
                catch { s.Dispose(); throw; }
            },
        }) { BaseAddress = new Uri("http://docker/"), Timeout = TimeSpan.FromMinutes(15) };
    }

    public void Dispose() => _http.Dispose();

    public async Task<List<string>> FindAsync(string project, string service)
    {
        var filters = new JsonObject { ["label"] = new JsonArray($"com.docker.compose.project={project}", $"com.docker.compose.service={service}", "com.docker.compose.oneoff=False") };
        var list = (JsonArray)(await JsonAsync(HttpMethod.Get, "containers/json?all=1&filters=" + Uri.EscapeDataString(filters.ToJsonString())))!;
        return [.. list.Select(c => (string)c!["Id"]!)];
    }

    public async Task<JsonObject?> ContainerAsync(string idOrName) => (JsonObject?)await JsonAsync(HttpMethod.Get, $"containers/{Uri.EscapeDataString(idOrName)}/json", missing: true);
    public async Task<JsonObject?> ImageAsync(string idOrName) => (JsonObject?)await JsonAsync(HttpMethod.Get, $"images/{Uri.EscapeDataString(idOrName)}/json", missing: true);

    public async Task LoadAsync(string file)
    {
        await using var stream = File.OpenRead(file);
        var content = new StreamContent(stream);
        content.Headers.ContentType = new("application/x-tar");
        // Docker answers 200 before it has read the image, and reports a failure in the text.
        var answer = await TextAsync(HttpMethod.Post, "images/load?quiet=1", content);
        if (answer.Contains("\"errorDetail\"")) throw new DockerException("Docker could not read the server image. " + answer.Trim());
    }

    public Task TagAsync(string image, string name, string tag) => TextAsync(HttpMethod.Post, $"images/{Uri.EscapeDataString(image)}/tag?repo={Uri.EscapeDataString(name)}&tag={Uri.EscapeDataString(tag)}");
    public Task RemoveImageAsync(string idOrName) => TextAsync(HttpMethod.Delete, "images/" + Uri.EscapeDataString(idOrName));
    public Task StopAsync(string id) => TextAsync(HttpMethod.Post, $"containers/{id}/stop?t=60");
    public Task StartAsync(string id) => TextAsync(HttpMethod.Post, $"containers/{id}/start");
    public Task RenameAsync(string id, string name) => TextAsync(HttpMethod.Post, $"containers/{id}/rename?name={Uri.EscapeDataString(name)}");
    public async Task<string> CreateAsync(string name, JsonObject body) =>
        (string)(await JsonAsync(HttpMethod.Post, "containers/create?name=" + Uri.EscapeDataString(name), JsonContent.Create(body)))!["Id"]!;
    /// <summary>Leaves the volumes, even those without a name.</summary>
    public Task RemoveAsync(string id) => TextAsync(HttpMethod.Delete, $"containers/{id}?force=1&v=0");

    public async Task<string> LogsAsync(string id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"containers/{id}/logs?stdout=1&stderr=1&tail=30", null);
        var data = await response.Content.ReadAsByteArrayAsync();
        // Each piece has a head of 8 bytes, with its length in the last four.
        var text = new StringBuilder();
        for (var i = 0; i + 8 <= data.Length;)
        {
            var length = Math.Min(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(i + 4)), data.Length - i - 8);
            if (length < 0) break;
            text.Append(Encoding.UTF8.GetString(data, i + 8, length));
            i += 8 + length;
        }
        return text.ToString();
    }

    private async Task<JsonNode?> JsonAsync(HttpMethod method, string path, HttpContent? content = null, bool missing = false) =>
        await TextAsync(method, path, content, missing) is { Length: > 0 } text ? JsonNode.Parse(text) : null;

    private async Task<string> TextAsync(HttpMethod method, string path, HttpContent? content = null, bool missing = false)
    {
        using var response = await SendAsync(method, path, content);
        // 304: already started or stopped.
        if (missing && response.StatusCode == HttpStatusCode.NotFound) return "";
        var text = await response.Content.ReadAsStringAsync();
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotModified) return text;
        string? reason = null;
        try { reason = (string?)JsonNode.Parse(text)?["message"]; } catch (System.Text.Json.JsonException) { }
        throw new DockerException($"Docker answered: {(reason ?? response.StatusCode.ToString()).TrimEnd('.')}.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content)
    {
        try { return await _http.SendAsync(new HttpRequestMessage(method, path) { Content = content }); }
        catch (HttpRequestException ex) { throw new DockerException("Docker cannot be reached. " + ex.Message); }
        catch (TaskCanceledException) { throw new DockerException("Docker took too long to answer."); }
    }
}
