using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Core.Updates;
using DeviceRepo.Desktop.Services;
using DeviceRepo.Desktop.Views;
using DeviceRepo.Tests;

namespace DeviceRepo.Desktop.Tests;

/// <summary>Two copies of the app and a real server, over HTTP.</summary>
public sealed class SyncTests : IAsyncLifetime
{
    private readonly TempFolder _folder = new();
    private Process? _server;
    private string _address = "", _secure = "";

    private static int FreePort()
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        return ((IPEndPoint)free.LocalEndpoint).Port;
    }

    private static ProcessStartInfo ServerProgram(params string[] arguments)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "DeviceRepo.slnx"))) folder = folder.Parent;
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
        return new ProcessStartInfo("dotnet", [Path.Combine(folder.FullName, "src", "DeviceRepo.Server", "bin", configuration, "net10.0", "DeviceRepo.Server.dll"), .. arguments]);
    }

    private void Start(int port, params (string Key, string Value)[] more)
    {
        var start = ServerProgram();
        foreach (var (key, value) in new[] { ("UPDATE_CHECK", "off"), ("DATA_DIR", Path.Combine(_folder.Path, "server")), ("ADMIN_USERNAME", "admin"), ("ADMIN_PASSWORD", "a long password"), ("URLS", $"http://127.0.0.1:{port};{_secure}") }.Concat(more)) start.Environment[key] = value;
        _server = Process.Start(start)!;
    }

    public async Task InitializeAsync()
    {
        var port = FreePort();
        (_address, _secure) = ($"http://127.0.0.1:{port}", $"https://127.0.0.1:{FreePort()}");
        Start(port);
        await Ready();
    }

    private async Task Ready()
    {
        using var http = new HttpClient();
        for (var i = 0; i < 100; i++) { try { if ((await http.GetAsync(_address + "/api/info")).IsSuccessStatusCode) return; } catch (HttpRequestException) { } await Task.Delay(150); }
        throw new InvalidOperationException("The server did not start.");
    }

    public Task DisposeAsync() { Stop(); _folder.Dispose(); return Task.CompletedTask; }
    private void Stop() { if (_server is { HasExited: false }) { _server.Kill(); _server.WaitForExit(); } }

    [Fact]
    public async Task A_user_deletes_in_the_app_and_restores_from_the_recycle_bin_of_the_server()
    {
        using var office = AppState.Open(Path.Combine(_folder.Path, "office"));
        using var site = AppState.Open(Path.Combine(_folder.Path, "site"));
        await office.SignInAsync(_address, "admin", "a long password");
        using (var http = new HttpClient { BaseAddress = new Uri(_address) })
        {
            http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
            (await http.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "a long password" })).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync("/api/users", new { userName = "sam", password = "a long password", isAdmin = false })).EnsureSuccessStatusCode();
        }
        await site.SignInAsync(_address, "sam", "a long password");
        var id = office.Repository.Import([Samples.GsdFile(), Samples.Eds()], new())[0].DeviceId!;
        var other = office.Repository.Search(new()).Items.Single(d => d.Id != id).Id;
        office.Repository.AddDocument(id, "manual.pdf", Samples.Pdf("One"), "Manual", "admin");
        await office.SyncAsync(); await site.SyncAsync();
        site.Repository.DeleteAttachment(site.Repository.GetDevice(id).Documents[0].Id, site.Author);
        office.Repository.SetDeviceDeleted(other, true, office.Author);
        await office.SyncAsync();

        // Asking for the bin sends the deletion first.
        var item = Assert.Single((await site.GetRecycledAsync())!.Items);
        Assert.Equal(("Manual", 0), (item.Name, site.Unsent));
        Assert.Equal(2, (await office.GetRecycledAsync())!.Items.Count);
        await site.RestoreAsync(item.Id);
        Assert.Single(site.Repository.GetDevice(id).Documents);

        // What the administrator deleted is not offered to others, and stays deleted if someone tries.
        Assert.False(site.CanPutBack(site.Repository.GetDevice(other).Device)); Assert.True(office.CanPutBack(office.Repository.GetDevice(other).Device));
        await Assert.ThrowsAsync<DeviceRepoException>(() => site.RestoreAsync(other));
        await ViewTests.Session.Dispatch(async () =>
        {
            var window = new MainWindow(office) { Width = 1280, Height = 800 };
            window.Show(); window.Open("recycled");
            string[] Texts() => [.. window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];
            for (var i = 0; i < 100 && !Texts().Any(t => t.Contains("by admin")); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(50); }
            Assert.Contains(Texts(), t => t.Contains("by admin"));
            ViewTests.Shot(window, "recycled-server"); ViewTests.AssertFits(window, "recycled");
            window.Close();
            return 0;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task The_app_searches_a_catalogue_and_copies_from_it()
    {
        Stop(); Start(new Uri(_address).Port, ("SERVER_MODE", "catalogue")); await Ready();
        using (var http = new HttpClient { BaseAddress = new Uri(_address) })
        {
            http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
            (await http.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "a long password" })).EnsureSuccessStatusCode();
            (await http.PostAsync("/api/import", new MultipartFormDataContent { { new ByteArrayContent(Samples.GsdFile().Data), "files", Samples.GsdFile().Name }, { new ByteArrayContent(Samples.Eds().Data), "files", Samples.Eds().Name } })).EnsureSuccessStatusCode();
        }
        // A certificate that nobody has confirmed stops it, as with the app's own server.
        using (var unknown = new CatalogueClient(new Catalogue("", _secure + "/")))
        {
            var problem = await Assert.ThrowsAsync<UntrustedCertificateException>(() => unknown.CheckAsync());
            using var known = new CatalogueClient(new Catalogue("", _secure + "/", problem.Fingerprint));
            await known.CheckAsync();
        }
        using var app = AppState.Open(Path.Combine(_folder.Path, "app"));
        app.Repository.AddCatalogue(_address, null, app.Author);
        await ViewTests.Session.Dispatch(async () =>
        {
            var window = new MainWindow(app) { Width = 700, Height = 700 };
            window.Show(); window.Open("catalogues");
            Button[] Named(Control root, string name) => [.. root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && (b.Content as string == name || b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == name)))];
            async Task Until(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(50); } Assert.True(done()); }
            await Until(() => Named(window, "Copy").Length == 2);
            ViewTests.Shot(window, "catalogues"); ViewTests.AssertFits(window, "catalogues");
            Named(window, "Copy")[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.OwnedWindows.Count == 1);
            Named(window.OwnedWindows[0], "Copy")[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => Named(window, "Open").Length == 1);
            ViewTests.Shot(window, "catalogues-copied"); ViewTests.AssertFits(window, "catalogues");
            Assert.Equal(1, app.Repository.Search(new()).Total);
            window.Open("catalogues"); await Until(() => Named(window, "Open").Length == 1 && Named(window, "Copy").Length == 1);
            window.Close();
            return 0;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task A_shared_project_is_deleted_on_request_and_the_choice_of_versions_goes_along()
    {
        using var office = AppState.Open(Path.Combine(_folder.Path, "office"));
        using var site = AppState.Open(Path.Combine(_folder.Path, "site"));
        await office.SignInAsync(_address, "admin", "a long password");
        using (var http = new HttpClient { BaseAddress = new Uri(_address) })
        {
            http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
            (await http.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "a long password" })).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync("/api/users", new { userName = "sam", password = "a long password", isAdmin = false })).EnsureSuccessStatusCode();
        }
        await site.SignInAsync(_address, "sam", "a long password");
        var keep = office.Repository.CreateProject(new() { Name = "Line 4", Access = Access.View }, office.Viewer).Id;
        var drop = office.Repository.CreateProject(new() { Name = "Line 5", Access = Access.Edit }, office.Viewer).Id;
        office.Repository.SaveVersion(keep, false, "As ordered", office.Viewer);
        await office.SyncAsync(); await site.SyncAsync();
        Assert.Equal("As ordered", Assert.Single(site.Repository.GetVersions(keep, site.Viewer)).Comment);
        Assert.False(site.Repository.MayDeleteVersions(site.Viewer)); Assert.True(office.Repository.MayDeleteVersions(office.Viewer));

        Assert.Throws<DeviceRepoException>(() => site.SetPrivateVersions(11));
        site.SetPrivateVersions(4); await site.SyncAsync();
        using (var other = AppState.Open(Path.Combine(_folder.Path, "other")))
        {
            await other.SignInAsync(_address, "sam", "a long password"); await other.SyncAsync();
            Assert.Equal(4, other.Repository.GetPrivateVersions(null));
        }

        await site.RequestDeletionAsync(keep, "Never built"); await site.RequestDeletionAsync(drop, null);
        await Assert.ThrowsAsync<DeviceRepoException>(() => site.RequestDeletionAsync(drop, null));
        Assert.Equal(2, site.Requests.Count); Assert.Empty(office.Requests);
        await office.SyncAsync();
        await ViewTests.Session.Dispatch(async () =>
        {
            var window = new MainWindow(office) { Width = 1280, Height = 800 };
            window.Show(); window.Open("projects");
            for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
            string[] Texts() => [.. window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];
            Assert.Contains("2 requests to delete a project wait for your decision.", Texts()); Assert.Contains("Never built", Texts());
            ViewTests.Shot(window, "requests"); ViewTests.AssertFits(window, "requests");
            window.ShowProject(keep); Dispatcher.UIThread.RunJobs(); ViewTests.Shot(window, "request-project"); ViewTests.AssertFits(window, "request-project");
            window.Close();
            window = new MainWindow(site) { Width = 640, Height = 480 };
            window.Show(); window.ShowProject(keep); Dispatcher.UIThread.RunJobs();
            Assert.Contains("You asked to delete Line 4. An administrator has not decided yet.", Texts());
            ViewTests.Shot(window, "request-own"); ViewTests.AssertFits(window, "request-own");
            window.Close();
            return 0;
        }, CancellationToken.None);

        string Id(string project) => office.Requests.Single(r => r.ProjectId == project).Id;
        await office.DecideDeletionAsync(Id(keep), false, "Still needed"); await office.DecideDeletionAsync(Id(drop), true, null);
        Assert.Empty(office.Requests); Assert.Throws<NotFoundException>(() => office.Repository.GetProject(drop, office.Viewer));
        await site.SyncAsync();
        Assert.Equal([("Line 4", RequestStates.Refused, "Still needed"), ("Line 5", RequestStates.Deleted, null)], site.Requests.Select(r => (r.Project, r.State, r.Answer)).Order());
        Assert.Throws<NotFoundException>(() => site.Repository.GetProject(drop, site.Viewer));
        foreach (var r in site.Requests.ToList()) await site.DismissRequestAsync(r.Id);
        Assert.Empty(site.Requests);
    }

    [Fact]
    public async Task Apps_share_their_library_and_projects_and_keep_working_offline()
    {
        using var office = AppState.Open(Path.Combine(_folder.Path, "office"));
        using var site = AppState.Open(Path.Combine(_folder.Path, "site"));
        await Assert.ThrowsAsync<DeviceRepoException>(() => office.SignInAsync(_address, "admin", "wrong"));

        // Work done before the app ever saw a server is sent once it does.
        office.Repository.Import([Samples.GsdFile(), Samples.Eds()], new ImportOptions());
        var project = office.Repository.CreateProject(new() { Name = "Line 4", Access = Access.Edit }, office.Viewer);
        office.Repository.AddDevicesToProject(project.Id, office.Repository.Search(new()).Items.Select(d => d.Id), office.Viewer);
        await office.SignInAsync(_address, "admin", "a long password");
        Assert.NotNull(await office.SyncAsync());
        Assert.Equal((SyncState.Idle, 0), (office.State, office.Unsent));

        site.Repository.OfflineMode = OfflineMode.DeviceFiles;
        await site.SignInAsync(_address, "admin", "a long password");
        Assert.NotNull(await site.SyncAsync());
        Assert.Equal(2, site.Repository.Search(new()).Total);
        Assert.Equal(2, site.Repository.GetProject(project.Id, site.Viewer).Files.Count);

        // Both change the same file while the server is away.
        Stop();
        var line = site.Repository.GetDevice(site.Repository.Search(new() { Formats = ["GSD"] }).Items[0].Id).Lines[0];
        var text = site.Repository.GetText(site.Repository.GetRevision(line.CurrentId)).Text;
        site.Repository.SaveText(line.CurrentId, text + "; site\r\n", "On site", "sam");
        office.Repository.SaveText(line.CurrentId, text + "; office\r\n", "In the office", "pat");
        Assert.Null(await site.SyncAsync());
        Assert.Equal(SyncState.Offline, site.State);
        Assert.Contains("does not answer", site.StateText);
        Assert.True(site.Unsent > 0);

        Start(new Uri(_address).Port); await Ready();
        Assert.NotNull(await site.SyncAsync()); Assert.NotNull(await office.SyncAsync()); Assert.NotNull(await site.SyncAsync());
        foreach (var app in new[] { site, office })
        {
            var merged = app.Repository.GetDevice(app.Repository.Search(new() { Formats = ["GSD"] }).Items[0].Id).Lines[0];
            Assert.True(merged.Conflict);
            Assert.Equal(3, merged.Revisions.Count);
        }
        using var again = AppState.Open(Path.Combine(_folder.Path, "copy")); // a third, new computer
        await again.SignInAsync(_address, "admin", "a long password"); await again.SyncAsync();
        Assert.Equal(2, again.Repository.Search(new()).Total);
    }

    [Fact]
    public async Task A_certificate_is_confirmed_once_and_a_changed_one_stops_the_sync()
    {
        const string password = "a long password";
        using var app = AppState.Open(Path.Combine(_folder.Path, "app"));
        app.Repository.Import([Samples.GsdFile()], new ImportOptions());
        var unknown = await Assert.ThrowsAsync<UntrustedCertificateException>(() => app.SignInAsync(_secure, "admin", password));
        Assert.Null(unknown.Confirmed);
        Assert.Contains("self-signed", unknown.Reason);
        await Assert.ThrowsAsync<UntrustedCertificateException>(() => app.SignInAsync(_secure, "admin", password, "00:11"));
        Assert.Null(app.Settings.Server);
        await app.SignInAsync(_secure, "admin", password, unknown.Fingerprint);
        Assert.NotNull(await app.SyncAsync());
        Assert.Equal(0, app.Unsent);

        // The administrator, whose browser takes any certificate here.
        using var browser = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }, PooledConnectionLifetime = TimeSpan.Zero });
        browser.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await browser.PostAsJsonAsync(_secure + "/api/auth/login", new { userName = "admin", password })).EnsureSuccessStatusCode();
        (await browser.PostAsJsonAsync(_secure + "/api/https/self-signed", new { names = new[] { "127.0.0.1" } })).EnsureSuccessStatusCode();

        app.Repository.Import([Samples.Eds()], new ImportOptions());
        Assert.Null(await app.SyncAsync());
        Assert.Equal((SyncState.CertificateProblem, unknown.Fingerprint), (app.State, app.CertificateProblem!.Confirmed));
        Assert.True(app.Unsent > 0);
        app.TrustCertificate(app.CertificateProblem.Fingerprint);
        Assert.NotNull(await app.SyncAsync());
        Assert.Equal(0, app.Unsent);

        // Turning HTTP off closes the port at once, and a restart keeps it closed.
        async Task<bool> Answers(string address) { try { return (await browser.GetAsync(address + "/api/info")).IsSuccessStatusCode; } catch (HttpRequestException) { return false; } }
        async Task Becomes(string address, bool answers) { for (var i = 0; i < 100 && await Answers(address) != answers; i++) await Task.Delay(100); Assert.Equal(answers, await Answers(address)); }
        Assert.True(await Answers(_address));
        (await browser.PutAsJsonAsync(_secure + "/api/https/http", new { off = true })).EnsureSuccessStatusCode();
        await Becomes(_address, false);
        Assert.NotNull(await app.SyncAsync());
        Stop(); Start(new Uri(_address).Port);
        await Becomes(_secure, true);
        Assert.False(await Answers(_address));
        Assert.NotNull(await app.SyncAsync());
        (await browser.PutAsJsonAsync(_secure + "/api/https/http", new { off = false })).EnsureSuccessStatusCode();
        await Becomes(_address, true);
    }

    [Fact]
    public async Task A_newer_app_comes_over_https_alone_and_only_from_the_confirmed_server()
    {
        var file = System.Security.Cryptography.RandomNumberGenerator.GetBytes(300_000);
        var kind = OperatingSystem.IsWindows() ? ReleaseKinds.WindowsPortable : ReleaseKinds.LinuxTar;
        var apps = Directory.CreateDirectory(Path.Combine(_folder.Path, "server", "downloads", "apps", AppUpdate.OwnVersion)).FullName;
        File.WriteAllBytes(Path.Combine(apps, "app.bin"), file);
        UpdateFiles.Write(Path.Combine(apps, "release.json"), new ReleaseManifest(AppUpdate.OwnVersion, 1, 2, [new("app.bin", kind, file.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file)))]));
        using var app = AppState.Open(Path.Combine(_folder.Path, "app"), ReleaseKey.None);
        var unknown = await Assert.ThrowsAsync<UntrustedCertificateException>(() => app.SignInAsync(_secure, "admin", "a long password"));
        await app.SignInAsync(_secure, "admin", "a long password", unknown.Fingerprint);

        using var browser = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }, PooledConnectionLifetime = TimeSpan.Zero });
        browser.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        (await browser.PostAsJsonAsync(_secure + "/api/auth/login", new { userName = "admin", password = "a long password" })).EnsureSuccessStatusCode();
        (await browser.PutAsJsonAsync(_secure + "/api/https/http", new { off = true })).EnsureSuccessStatusCode();
        Stop(); Start(new Uri(_address).Port, ("MINIMUM_APP_PROTOCOL", $"{SyncClient.Protocol + 1}"));
        for (var i = 0; i < 100; i++) { try { if ((await browser.GetAsync(_secure)).IsSuccessStatusCode) break; } catch (HttpRequestException) { } await Task.Delay(150); }
        await Assert.ThrowsAsync<HttpRequestException>(() => browser.GetAsync(_address));

        Assert.Null(await app.SyncAsync());
        Assert.Equal((SyncState.UpdateNeeded, true), (app.State, app.Update!.Required));
        Assert.Equal(file, File.ReadAllBytes(Assert.Single(await app.DownloadUpdateAsync(app.Update, _folder.Path))));

        // An installer must not come from a server that only claims to be this one.
        app.TrustCertificate("00:11");
        await Assert.ThrowsAsync<UntrustedCertificateException>(() => app.DownloadUpdateAsync(app.Update!, _folder.Path));
    }

    [Fact]
    public async Task Files_come_when_they_are_opened_or_kept_and_new_work_is_never_removed()
    {
        using var office = AppState.Open(Path.Combine(_folder.Path, "office"));
        using var site = AppState.Open(Path.Combine(_folder.Path, "site"));
        foreach (var app in new[] { office, site }) await app.SignInAsync(_address, "admin", "a long password");
        var id = office.Repository.Import([Samples.GsdFile()], new ImportOptions())[0].DeviceId!;
        var other = office.Repository.Import([Samples.Eds()], new ImportOptions())[0].DeviceId!;
        var manual = office.Repository.AddDocument(id, "manual.pdf", Samples.Pdf("Hello"), "Manual", null);
        await office.SyncAsync();
        Assert.Equal(0, (await site.SyncAsync())!.FilesReceived);
        Assert.Equal(2, site.Repository.Search(new()).Total);

        await site.FetchAsync([manual.Sha256!]);
        var copy = site.CopyToOpen(site.Repository.GetAttachment(manual.Id));
        Assert.Equal(("manual.pdf", true), (Path.GetFileName(copy), new FileInfo(copy).IsReadOnly));
        site.Repository.KeepOffline([id], new(true, false));
        Assert.Equal(1, (await site.SyncAsync())!.FilesReceived);

        Stop();
        var line = site.Repository.GetDevice(id).Lines[0];
        var edited = site.Repository.SaveText(line.CurrentId, site.Repository.GetText(site.Repository.GetRevision(line.CurrentId)).Text + "; x\r\n", "On site", "sam");
        site.Repository.ReleaseOffline([id]);
        Assert.True(site.Repository.Blobs.Exists(edited.Sha256));
        Assert.False(site.Repository.Blobs.Exists(manual.Sha256!));
        var refused = await Assert.ThrowsAsync<DeviceRepoException>(() => site.FetchAsync([office.Repository.GetRevision(office.Repository.GetDevice(other).Lines[0].CurrentId).Sha256]));
        Assert.Contains("not on this computer", refused.Message);
        Assert.Equal(1, await site.TryFetchAsync([manual.Sha256!]));

        Start(new Uri(_address).Port); await Ready();
        await site.SyncAsync(); await office.SyncAsync();
        var arrived = Assert.Single(office.Repository.GetDevice(id).Lines[0].Revisions, r => r.Origin == Origins.Modified);
        Assert.Equal("On site", arrived.Notes);
        Assert.Contains("; x", office.Repository.GetText(arrived).Text);
    }

    /// <summary>Runs a command of the server's program, as "docker compose run --rm snapshots" does.</summary>
    private int Command(params string[] command)
    {
        var start = ServerProgram(command);
        start.Environment["DATA_DIR"] = Path.Combine(_folder.Path, "server"); start.Environment["SNAPSHOTS_DIR"] = Path.Combine(_folder.Path, "snapshots");
        using var process = Process.Start(start)!;
        Assert.True(process.WaitForExit(60_000));
        return process.ExitCode;
    }

    [Fact]
    public async Task Work_after_a_snapshot_of_the_running_server_returns_when_it_is_restored()
    {
        using var office = AppState.Open(Path.Combine(_folder.Path, "office"));
        using var site = AppState.Open(Path.Combine(_folder.Path, "site"));
        foreach (var app in new[] { office, site }) await app.SignInAsync(_address, "admin", "a long password");
        office.Repository.Import([Samples.GsdFile()], new ImportOptions());
        await office.SyncAsync(); await site.SyncAsync();
        Assert.Equal(0, Command("snapshot"));

        // The same run of the server goes on, so only the snapshot itself can tell the apps that they are past it.
        office.Repository.Import([Samples.Eds()], new ImportOptions());
        await office.SyncAsync(); await site.SyncAsync();
        Assert.Equal(1, Command("restore", "latest"));
        Stop();
        Assert.Equal(0, Command("restore", "latest"));
        Start(new Uri(_address).Port); await Ready();

        using var third = AppState.Open(Path.Combine(_folder.Path, "third"));
        await third.SignInAsync(_address, "admin", "a long password"); await third.SyncAsync();
        Assert.Equal(1, third.Repository.Search(new()).Total);
        third.Repository.Import([Samples.Iodd()], new ImportOptions()); await third.SyncAsync();
        // The users were kept, so the apps are still signed in.
        for (var i = 0; i < 2; i++) foreach (var app in new[] { office, site, third }) Assert.NotNull(await app.SyncAsync());
        foreach (var app in new[] { office, site, third }) Assert.Equal((3, 0), (app.Repository.Search(new()).Total, app.Repository.CountUnsent()));
    }

    [Fact]
    public async Task Work_after_a_backup_returns_when_the_server_is_restored()
    {
        using var office = AppState.Open(Path.Combine(_folder.Path, "office"));
        using var site = AppState.Open(Path.Combine(_folder.Path, "site"));
        foreach (var app in new[] { office, site }) await app.SignInAsync(_address, "admin", "a long password");
        office.Repository.Import([Samples.GsdFile()], new ImportOptions());
        await office.SyncAsync(); await site.SyncAsync();

        string data = Path.Combine(_folder.Path, "server"), backup = Path.Combine(_folder.Path, "backup");
        Stop(); Copy(data, backup);
        Start(new Uri(_address).Port); await Ready();

        // Both apps move on past the backup.
        office.Repository.Import([Samples.Eds()], new ImportOptions());
        var project = office.Repository.CreateProject(new() { Name = "After the backup", Access = Access.Edit }, office.Viewer);
        await office.SyncAsync(); await site.SyncAsync();
        Assert.Equal(2, site.Repository.Search(new()).Total);

        Stop(); Directory.Delete(data, true); Copy(backup, data);
        Start(new Uri(_address).Port); await Ready();

        // A new change now gets a number that both apps have already passed.
        using var third = AppState.Open(Path.Combine(_folder.Path, "third"));
        await third.SignInAsync(_address, "admin", "a long password"); await third.SyncAsync();
        Assert.Equal(1, third.Repository.Search(new()).Total);
        third.Repository.Import([Samples.Iodd()], new ImportOptions()); await third.SyncAsync();

        // The site app only has the details of what the office added, so it has to wait for the office to send the contents.
        await site.SyncAsync();
        Assert.NotEqual(0, site.Repository.CountUnsent());
        await office.SyncAsync(); await site.SyncAsync(); await third.SyncAsync();
        foreach (var app in new[] { office, site, third })
        {
            Assert.Equal(3, app.Repository.Search(new()).Total);
            Assert.Equal("After the backup", app.Repository.GetProject(project.Id, app.Viewer).Project.Name);
            Assert.Equal(0, app.Repository.CountUnsent());
        }

        static void Copy(string from, string to)
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
            }
        }
    }
}
