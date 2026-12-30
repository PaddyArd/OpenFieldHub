using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DeviceRepo.Core.Updates;
using DeviceRepo.Updater;

namespace DeviceRepo.Tests;

/// <summary>The update helper with a made-up Docker. packaging/test-update.sh runs it with the real one.</summary>
public sealed class UpdaterTests : IDisposable
{
    /// <summary>The version that is installed. The helper refuses one that is older than itself, so this is far ahead.</summary>
    private const string Next = "99.1.0";
    private readonly TempFolder _folder = new();
    private readonly FakeDocker _docker;
    private UpdaterOptions _options;
    private string Library => Path.Combine(_options.Data, "library", "library.db");

    public UpdaterTests()
    {
        _options = new() { Data = _folder["data"], Downloads = _folder["downloads"], Backups = _folder["backups"], Key = ReleaseKey.None, Poll = TimeSpan.FromMilliseconds(1), ReadyWithin = TimeSpan.FromSeconds(5) };
        foreach (var f in new[] { _options.Downloads, _options.Backups, Path.GetDirectoryName(Library)! }) Directory.CreateDirectory(f);
        File.WriteAllText(Library, "old library");
        _docker = new FakeDocker(() => File.WriteAllText(Library, "upgraded library"));
    }

    public void Dispose() => _folder.Dispose();

    private DeviceRepo.Updater.Updater Helper() => new(_docker, _options, "helper", _ => { });

    private static byte[] Image(string architecture = "amd64", string layer = "blobs/sha256/aa", params (string Name, string Text)[] more)
    {
        var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip))
        {
            void Add(string name, string text) => tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
            Add(layer, "a layer"); Add("blobs/sha256/cc", $$"""{"architecture":"{{architecture}}"}""");
            foreach (var (name, text) in more) Add(name, text);
            Add("manifest.json", $$"""[{"Config":"blobs/sha256/cc","RepoTags":["postgres:latest"],"Layers":["{{layer}}","{{layer}}"]}]""");
        }
        return stream.ToArray();
    }

    private void Ask(byte[] image, string version = Next, string id = "1", TimeSpan age = default, string? sha = null, string file = "server.tar.gz")
    {
        File.WriteAllBytes(Path.Combine(_options.Downloads, "server.tar.gz"), image);
        UpdateFiles.Write(Path.Combine(_options.Downloads, UpdateFiles.Request), new UpdateRequest(id, "2.3.0", version, file, sha ?? Convert.ToHexStringLower(SHA256.HashData(image)), "boss", DateTimeOffset.UtcNow - age));
    }

    private void AssertOldRuns()
    {
        var only = Assert.Single(_docker.Containers);
        Assert.Equal(("old", "server-1", true, "old-image"), (only.Id, only.Name, only.Running, _docker.Tags["device-file-repository:latest"]));
        Assert.DoesNotContain("device-file-repository:previous", _docker.Tags.Keys);
        Assert.Equal("old library", File.ReadAllText(Library));
        Assert.Equal([Library], Directory.EnumerateFiles(_options.Data, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_update_backs_up_and_replaces_the_container()
    {
        var helper = Helper();
        await helper.StartAsync();
        await helper.CheckAsync();
        Assert.Equal(UpdateStep.Idle, helper.Status.Step);

        Ask(Image());
        await helper.CheckAsync();
        Assert.Equal((UpdateStep.Done, null), (helper.Status.Step, helper.Status.Message));
        var now = Assert.Single(_docker.Containers);
        Assert.Equal(("server-1", true, "new-image", "old-image"), (now.Name, now.Running, _docker.Tags["device-file-repository:latest"], _docker.Tags["device-file-repository:previous"]));
        Assert.Equal(2, _docker.Tags.Count);
        Assert.Equal("upgraded library", File.ReadAllText(Library));
        Assert.Equal(["status.json", helper.Status.Backup], Directory.EnumerateFiles(_options.Backups).Select(f => Path.GetFileName(f)!).OrderDescending());

        // The backup holds the library from before, and a request is only carried out once, even by a helper that starts again.
        Backup.Restore(Path.Combine(_options.Backups, helper.Status.Backup!), _options.Data);
        Assert.Equal("old library", File.ReadAllText(Library));
        var calls = _docker.Calls;
        var again = Helper(); await again.StartAsync(); await again.CheckAsync();
        Assert.Equal(calls, _docker.Calls);
        Assert.Equal(UpdateStep.Done, UpdateFiles.Read<UpdaterStatus>(Path.Combine(_options.Backups, UpdateFiles.Status))!.Step);
    }

    [Fact]
    public async Task A_version_that_the_publisher_did_not_sign_is_refused_whatever_the_server_says()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _options = _options with { Key = new ReleaseKey(key.ExportSubjectPublicKeyInfoPem()) };
        var image = Image();
        async Task<(UpdateStep, string?)> Try(string id, string version, byte[] manifest, byte[] signature)
        {
            File.WriteAllBytes(Path.Combine(_options.Downloads, UpdateFiles.Manifest), manifest); File.WriteAllBytes(Path.Combine(_options.Downloads, UpdateFiles.Signature), signature);
            Ask(image, version, id);
            var helper = Helper(); await helper.StartAsync(); await helper.CheckAsync();
            return (helper.Status.Step, helper.Status.Message);
        }
        byte[] Manifest(string version, byte[] of, string kind = "server") => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new ReleaseManifest(version, 1, 2, [new("server.tar.gz", kind, of.Length, Convert.ToHexStringLower(SHA256.HashData(of)))]), System.Text.Json.JsonSerializerOptions.Web);
        byte[] Sign(byte[] data) => key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        var good = Manifest(Next, image);
        Assert.Contains("not signed", (await Try("a", Next, good, [1, 2, 3])).Item2);
        Assert.Contains("not signed", (await Try("b", "99.2.0", good, Sign(good))).Item2);
        foreach (var (id, wrong) in new[] { ("c", Manifest(Next, [1])), ("d", Manifest(Next, image, "linux-tar")) }) Assert.Contains("not signed", (await Try(id, Next, wrong, Sign(wrong))).Item2);
        var old = Manifest("1.0.0", image);
        Assert.Contains("older", (await Try("e", "1.0.0", old, Sign(old))).Item2);
        AssertOldRuns();
        Assert.Equal((UpdateStep.Done, null), await Try("f", Next, good, Sign(good)));
    }

    [Fact]
    public async Task A_version_that_does_not_start_is_taken_back_with_the_library()
    {
        _docker.NewVersionWorks = false;
        var helper = Helper();
        Ask(Image());
        await helper.CheckAsync();
        AssertOldRuns();
        Assert.Equal(UpdateStep.Failed, helper.Status.Step);
        Assert.Contains("stopped again right after its start. Version 2.3.0 runs again, with the library from before", helper.Status.Message);
    }

    [Fact]
    public async Task Going_back_works_even_if_someone_removed_the_old_container()
    {
        _docker.NewVersionWorks = false;
        _docker.OnStart = () => _docker.Containers.RemoveAll(c => c.Old);
        var helper = Helper();
        Ask(Image());
        await helper.CheckAsync();
        Assert.Contains("runs again", helper.Status.Message);
        var only = Assert.Single(_docker.Containers);
        Assert.Equal(("server-1", true, true, "old library"), (only.Name, only.Running, only.Old, File.ReadAllText(Library)));
    }

    [Fact]
    public async Task A_break_at_any_moment_ends_with_one_working_version()
    {
        foreach (var works in new[] { true, false })
            for (var at = 1; ; at++)
            {
                using var test = new UpdaterTests();
                test._docker.NewVersionWorks = works;
                test._docker.CrashAt = at;
                test.Ask(Image());
                var crashed = false;
                try { await test.Helper().CheckAsync(); } catch (FakeDocker.Crash) { crashed = true; }
                if (!crashed) break;
                test._docker.CrashAt = 0;
                var next = test.Helper();
                await next.StartAsync(); await next.CheckAsync();
                Assert.False(next.Status.Busy);
                var only = Assert.Single(test._docker.Containers);
                Assert.True(only.Running, $"Nothing runs after a break at call {at}.");
                if (next.Status.Step == UpdateStep.Done) Assert.Equal(("new-image", "upgraded library"), (test._docker.Tags["device-file-repository:latest"], File.ReadAllText(test.Library)));
                else test.AssertOldRuns();
            }
    }

    [Fact]
    public async Task The_helper_is_never_seen_idle_with_a_request_that_is_not_finished()
    {
        var seen = new List<UpdaterStatus>();
        var helper = new DeviceRepo.Updater.Updater(_docker, _options, "helper", _ => seen.Add(UpdateFiles.Read<UpdaterStatus>(Path.Combine(_options.Backups, UpdateFiles.Status))!));
        Ask(Image());
        await helper.CheckAsync();
        Assert.NotEmpty(seen);
        Assert.All(seen, s => Assert.True(s.Busy));
    }

    [Theory]
    [InlineData("version"), InlineData("file"), InlineData("sha"), InlineData("arch"), InlineData("junk"), InlineData("old")]
    public async Task A_bad_request_changes_nothing(string what)
    {
        var helper = Helper();
        switch (what)
        {
            case "version": Ask(Image(), version: "2.4.0; rm"); break;
            case "file": Ask(Image(), file: "../backups/status.json"); break;
            case "sha": Ask(Image(), sha: new string('0', 64)); break;
            case "arch": Ask(Image("arm64")); break;
            case "junk": Ask("not an image"u8.ToArray()); break;
            case "old": Ask(Image(), age: TimeSpan.FromHours(1)); break;
        }
        await helper.CheckAsync();
        AssertOldRuns();
        Assert.Equal(0, _docker.Changes);
        if (what != "old") Assert.EndsWith("Nothing was changed.", helper.Status.Message);
    }

    [Fact]
    public void An_image_file_brings_no_other_images_or_names()
    {
        var (source, target) = (_folder["in.tar.gz"], _folder["out.tar"]);
        var image = Image(layer: "index.json", more: [("repositories", "{}"), ("oci-layout", "{}"), ("../../etc/passwd", "x")]);
        File.WriteAllBytes(source, image);
        ServerImage.Prepare(source, Convert.ToHexStringLower(SHA256.HashData(image)), target, "device-file-repository", "2.4.0", "amd64");
        var found = new Dictionary<string, string>();
        using (var tar = new TarReader(File.OpenRead(target)))
            while (tar.GetNextEntry() is { } entry) found[entry.Name] = new StreamReader(entry.DataStream!).ReadToEnd();
        Assert.Equal(["config.json", "layer-0.tar", "manifest.json"], found.Keys.Order());
        Assert.Equal("a layer", found["layer-0.tar"]);
        Assert.Equal("""[{"Config":"config.json","RepoTags":["device-file-repository:2.4.0"],"Layers":["layer-0.tar","layer-0.tar"]}]""", found["manifest.json"]);
    }

    [Fact]
    public void Restoring_gives_exactly_what_was_backed_up()
    {
        var data = _options.Data;
        Directory.CreateDirectory(Path.Combine(data, "empty")); File.WriteAllText(Path.Combine(data, "gone.txt"), "x");
        var file = Path.Combine(_options.Backups, Backup.NameFor("2.4.0"));
        Backup.Make(data, file);
        File.WriteAllText(Library, "changed"); File.Delete(Path.Combine(data, "gone.txt")); Directory.Delete(Path.Combine(data, "empty"));
        Directory.CreateDirectory(Path.Combine(data, "new", "deep")); File.WriteAllText(Path.Combine(data, "new", "deep", "file"), "x");
        var outside = _folder["outside"]; Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "mine"), "mine");
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(Path.Combine(data, "link"), outside); File.CreateSymbolicLink(Path.Combine(data, "gone.txt"), Path.Combine(outside, "mine")); }
        Backup.Restore(file, data);
        Assert.Equal(["empty", "gone.txt", "library", Path.Combine("library", "library.db")], Directory.EnumerateFileSystemEntries(data, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(data, p)).Order(StringComparer.Ordinal));
        Assert.Equal("old library", File.ReadAllText(Library));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(outside, "mine")));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));

        for (var i = 1; i <= 4; i++) File.WriteAllText(Path.Combine(_options.Backups, $"before-2.0.{i}-20200101-00000{i}.tar.gz"), "");
        File.WriteAllText(Path.Combine(_options.Backups, "my own.tar.gz"), "");
        Backup.Prune(_options.Backups, 2);
        Assert.Equal(3, Directory.EnumerateFiles(_options.Backups).Count());
    }

    [Fact]
    public void The_new_container_keeps_the_settings_but_not_those_of_the_old_image()
    {
        var old = (JsonObject)JsonNode.Parse("""
            {"Id":"abcdef123456789","Name":"/server-1","Config":{"Hostname":"abcdef123456","User":"1654","Env":["PORT=1","ASPNET_VERSION=10.0.1"],"Entrypoint":["dotnet","old.dll"],"Healthcheck":{"Test":["CMD","old"]},
              "Image":"device-file-repository","Labels":{"com.docker.compose.image":"sha256:old","com.docker.compose.service":"server","made":"old"}},
             "HostConfig":{"CapDrop":["ALL"],"Mounts":[{"Source":"library"}]},"NetworkSettings":{"Networks":{"net":{"Aliases":["server","abcdef123456"],"IPAddress":"172.18.0.2","IPAMConfig":null}}}}
            """)!;
        var image = (JsonObject)JsonNode.Parse("""{"Config":{"User":"1654","Env":["ASPNET_VERSION=10.0.1"],"Entrypoint":["dotnet","old.dll"],"Healthcheck":{"Test":["CMD","old"]},"Labels":{"made":"old"}}}""")!;
        var made = ContainerCopy.Make(old, image, new JsonObject { ["Id"] = "sha256:new" }, "device-file-repository");
        Assert.Equal("""{"User":"1654","Env":["PORT=1"],"Image":"device-file-repository","Labels":{"com.docker.compose.image":"sha256:new","com.docker.compose.service":"server"},"HostConfig":{"CapDrop":["ALL"],"Mounts":[{"Source":"library"}]},"NetworkingConfig":{"EndpointsConfig":{"net":{"Aliases":["server"],"IPAMConfig":null,"Links":null,"DriverOpts":null}}}}""", made.ToJsonString());
        old["Config"]!["User"] = "";
        Assert.Throws<InvalidDataException>(() => ContainerCopy.Make(old, image, [], "x"));
    }

    /// <summary>One server container, whose newer version changes the library when it starts.</summary>
    private sealed class FakeDocker(Action upgrade) : IDocker
    {
        public sealed class Crash : Exception;
        public sealed class Container { public required string Id, Name; public bool Running, Old; }
        public readonly List<Container> Containers = [new() { Id = "old", Name = "server-1", Running = true, Old = true }];
        public readonly Dictionary<string, string> Tags = new() { ["device-file-repository:latest"] = "old-image" };
        public bool NewVersionWorks = true;
        public int CrashAt, Changes, Calls;
        public Action? OnStart;

        /// <summary>Breaks off before or after the call has done its work.</summary>
        private Task Do(Action action)
        {
            Calls++;
            if (++Changes == CrashAt * 0.5 + 0.5) throw new Crash();
            action();
            if (Changes == CrashAt * 0.5) throw new Crash();
            return Task.CompletedTask;
        }
        private Container Get(string id) => Containers.FirstOrDefault(c => c.Id == id) ?? throw new DockerException("No such container.");

        public Task<List<string>> FindAsync(string project, string service) { Calls++; return Task.FromResult(Containers.Select(c => c.Id).ToList()); }
        public Task<JsonObject?> ContainerAsync(string id)
        {
            Calls++;
            if (id == "helper") return Task.FromResult((JsonObject?)JsonNode.Parse("""{"Config":{"Labels":{"com.docker.compose.project":"p"}}}"""));
            if (Containers.FirstOrDefault(c => c.Id == id || c.Name == id) is not { } c) return Task.FromResult<JsonObject?>(null);
            var well = c.Running && (c.Old || NewVersionWorks);
            return Task.FromResult<JsonObject?>(new JsonObject
            {
                ["Id"] = c.Id, ["Name"] = "/" + c.Name, ["Image"] = c.Old ? "old-image" : "new-image", ["RestartCount"] = well ? 0 : 3, ["Config"] = new JsonObject { ["Image"] = "device-file-repository", ["User"] = "1654" }, ["HostConfig"] = new JsonObject(),
                ["State"] = new JsonObject { ["Running"] = c.Running, ["Status"] = "running", ["Health"] = new JsonObject { ["Status"] = well ? "healthy" : "starting" } },
            });
        }
        public Task<JsonObject?> ImageAsync(string name) { Calls++; var id = Tags.GetValueOrDefault(name, name); return Task.FromResult(id is "old-image" or "new-image" ? new JsonObject { ["Id"] = id, ["Architecture"] = "amd64" } : null); }
        public Task LoadAsync(string file) => Do(() => { Assert.True(File.Exists(file)); Tags["device-file-repository:" + Next] = "new-image"; });
        public Task TagAsync(string image, string name, string tag) => Do(() => Tags[$"{name}:{tag}"] = image);
        public Task RemoveImageAsync(string name) => Do(() => { if (!Tags.Remove(name)) throw new DockerException("No such image."); });
        public Task StopAsync(string id) => Do(() => Get(id).Running = false);
        public Task StartAsync(string id) => Do(() => { var c = Get(id); if (Containers.Any(o => o != c && o.Running)) throw new DockerException("The port is in use."); c.Running = true; if (!c.Old) { upgrade(); OnStart?.Invoke(); } });
        public Task RenameAsync(string id, string name) => Do(() => { if (Containers.Any(c => c.Name == name)) throw new DockerException("The name is in use."); Get(id).Name = name; });
        public Task<string> CreateAsync(string name, JsonObject body) { var id = "made-" + Calls; Do(() => { if (Containers.Any(c => c.Name == name)) throw new DockerException("The name is in use."); Containers.Add(new() { Id = id, Name = name, Old = Tags["device-file-repository:latest"] == "old-image" }); }); return Task.FromResult(id); }
        public Task RemoveAsync(string id) => Do(() => Containers.Remove(Get(id)));
        public Task<string> LogsAsync(string id) => Task.FromResult("");
    }
}
