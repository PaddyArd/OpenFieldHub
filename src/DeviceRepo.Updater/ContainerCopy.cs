using System.Text.Json.Nodes;

namespace DeviceRepo.Updater;

/// <summary>Describes a container like another one, but with a newer image.</summary>
public static class ContainerCopy
{
    /// <summary>What Docker fills in from the image if the person set nothing.</summary>
    private static readonly string[] FromImage = ["Cmd", "Entrypoint", "WorkingDir", "Healthcheck", "Volumes", "ExposedPorts", "StopSignal", "Shell", "OnBuild"];

    public static JsonObject Make(JsonObject old, JsonObject oldImage, JsonObject newImage, string imageName)
    {
        var body = (JsonObject)old["Config"]!.DeepClone();
        var defaults = oldImage["Config"] as JsonObject ?? [];
        // The settings of the old image must not hide those of the new one. The user stays, so that no image can ask for root.
        foreach (var key in FromImage) if (JsonNode.DeepEquals(body[key], defaults[key])) body.Remove(key);
        if (string.IsNullOrEmpty((string?)body["User"]) || (string?)body["User"] is "0" or "root") throw new InvalidDataException("The server runs as root, which the update helper does not continue.");
        var known = (defaults["Env"] as JsonArray ?? []).Select(e => (string?)e).ToHashSet();
        body["Env"] = new JsonArray([.. (body["Env"] as JsonArray ?? []).Select(e => (string?)e).Where(e => !known.Contains(e)).Select(e => (JsonNode?)e)]);
        if (body["Labels"] is JsonObject labels)
        {
            foreach (var (key, value) in (defaults["Labels"] as JsonObject ?? []).ToList()) if (JsonNode.DeepEquals(labels[key], value)) labels.Remove(key);
            // docker compose compares this, and would make the container again.
            if (labels.ContainsKey("com.docker.compose.image")) labels["com.docker.compose.image"] = (string)newImage["Id"]!;
        }
        var id = (string)old["Id"]!;
        if ((string?)body["Hostname"] is { Length: > 0 } host && id.StartsWith(host)) body.Remove("Hostname");
        body.Remove("MacAddress");
        body["Image"] = imageName;
        body["HostConfig"] = old["HostConfig"]!.DeepClone();
        var networks = new JsonObject();
        foreach (var (name, value) in old["NetworkSettings"]?["Networks"] as JsonObject ?? [])
        {
            var aliases = (value?["Aliases"] as JsonArray ?? []).Select(a => (string)a!).Where(a => !id.StartsWith(a)).Select(a => (JsonNode)a);
            networks[name] = new JsonObject { ["Aliases"] = new JsonArray([.. aliases]), ["IPAMConfig"] = value?["IPAMConfig"]?.DeepClone(), ["Links"] = value?["Links"]?.DeepClone(), ["DriverOpts"] = value?["DriverOpts"]?.DeepClone() };
        }
        body["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = networks };
        return body;
    }
}
