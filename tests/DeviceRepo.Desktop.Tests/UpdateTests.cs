using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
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

/// <summary>What the app says when the server is newer. The server here is made up, as no newer one exists yet.</summary>
public sealed class UpdateTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly HttpListener _server = new();
    private readonly string _address;
    private readonly byte[] _file = RandomNumberGenerator.GetBytes(300_000);
    private int _minimum = SyncClient.Protocol;
    private string _version = "99.1.0";
    private ReleaseKey _key = ReleaseKey.None;
    private byte[]? _signed, _signature;

    public UpdateTests()
    {
        using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { free.Start(); _address = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}/"; }
        _server.Prefixes.Add(_address); _server.Start();
        _ = Task.Run(async () => { while (_server.IsListening) { try { Answer(await _server.GetContextAsync()); } catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { } } });
    }

    public void Dispose() { _server.Close(); _folder.Dispose(); }

    private void Answer(HttpListenerContext http)
    {
        var path = http.Request.Url!.AbsolutePath;
        var files = new[] { ReleaseKinds.WindowsSetup, ReleaseKinds.WindowsPortable, ReleaseKinds.LinuxDeb, ReleaseKinds.LinuxReaders, ReleaseKinds.LinuxTar }.Select(k => new ReleaseFile($"app-{k}.bin", k, _file.Length, Convert.ToHexStringLower(SHA256.HashData(_file)))).ToList();
        object? body = path switch
        {
            "/api/auth/token" => new SignInResult(new string('a', 64), "pat", false),
            "/api/info" => new ServerInfo("OpenFieldHub", _version, "lib", "pat", false, "run", true, SyncClient.Protocol, _minimum),
            "/api/apps" => new AppList(_version, files, _signed, _signature),
            "/api/sync/changes" => new PullResponse("lib", new SyncBatch(), 0, false),
            _ => null,
        };
        var data = body is null ? path.StartsWith("/api/apps/") ? _file : [] : JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web);
        if (body is null && data.Length == 0) http.Response.StatusCode = 404;
        http.Response.ContentType = body is null ? "application/octet-stream" : "application/json";
        http.Response.OutputStream.Write(data); http.Response.Close();
    }

    [Fact]
    public void A_library_from_before_the_new_name_stays_in_use()
    {
        var parent = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.Equal(Path.Combine(parent, "OpenFieldHub"), Program.NormalFolder(parent));
            Directory.CreateDirectory(Path.Combine(parent, "OpenFieldHub")); Directory.CreateDirectory(Path.Combine(parent, "DeviceFileRepository"));
            Assert.Equal(Path.Combine(parent, "DeviceFileRepository"), Program.NormalFolder(parent));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task A_required_update_stops_the_sync_and_can_be_downloaded()
    {
        _minimum = SyncClient.Protocol + 1;
        using var state = AppState.Open(Path.Combine(_folder.Path, "app"), _key);
        await state.SignInAsync(_address, "pat", "x");
        state.Repository.Import([Samples.Eds()], new ImportOptions());
        Assert.Null(await state.SyncAsync());
        Assert.Equal((SyncState.UpdateNeeded, "99.1.0", true), (state.State, state.Update!.Version, state.Update.Required));
        Assert.True(state.Unsent > 0);
        var file = Assert.Single(state.Update.Files); // the one for this system
        Assert.Equal(OperatingSystem.IsWindows() ? ReleaseKinds.WindowsPortable : ReleaseKinds.LinuxTar, file.Kind);
        Assert.Equal(_file, File.ReadAllBytes(Assert.Single(await state.DownloadUpdateAsync(state.Update, _folder.Path))));

        _version = AppUpdate.OwnVersion; _minimum = SyncClient.Protocol; // as after updating the app
        state.Repository.Import([], new ImportOptions());
        await state.SyncAsync();
        Assert.Null(state.Update);
    }

    [Fact]
    public async Task Installers_have_to_be_signed_once_the_app_knows_the_key()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _key = new ReleaseKey(ec.ExportSubjectPublicKeyInfoPem());
        using var state = AppState.Open(Path.Combine(_folder.Path, "app"), _key);
        await state.SignInAsync(_address, "pat", "x"); await state.SyncAsync();
        Assert.Empty(state.Update!.Files);
        Assert.Contains("not signed", state.Update.Problem);

        void Sign(string version, string sha)
        {
            var files = new[] { ReleaseKinds.WindowsPortable, ReleaseKinds.LinuxTar }.Select(k => new ReleaseFile($"app-{k}.bin", k, _file.Length, sha)).ToList();
            _signed = JsonSerializer.SerializeToUtf8Bytes(new ReleaseManifest(version, 1, 2, files), JsonSerializerOptions.Web);
            _signature = ec.SignData(_signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        Sign("99.0.0", Convert.ToHexStringLower(SHA256.HashData(_file)));
        await state.SyncAsync();
        Assert.Contains("not signed", state.Update.Problem);
        // The checksum that counts is the signed one, whatever the server says.
        Sign(_version, new string('0', 64));
        await state.SyncAsync();
        await Assert.ThrowsAsync<DeviceRepoException>(() => state.DownloadUpdateAsync(state.Update!, _folder.Path));
        Sign(_version, Convert.ToHexStringLower(SHA256.HashData(_file)));
        await state.SyncAsync();
        Assert.Equal(_file, File.ReadAllBytes(Assert.Single(await state.DownloadUpdateAsync(state.Update!, _folder.Path))));
    }

    [Fact]
    public void Only_web_addresses_are_opened()
    {
        foreach (var bad in new[] { "file:///c:/windows/system32/calc.exe", "ms-msdt:/id", "javascript:alert(1)", "\\\\host\\share", "", null }) Assert.Null(Repository.WebLink(bad));
        Assert.Equal("example.com", Repository.WebLink("https://example.com/x")!.Host);
    }

    [Fact]
    public void The_file_fits_the_way_the_app_was_installed()
    {
        ReleaseFile Of(string kind) => new(kind, kind, 1, "");
        ReleaseFile[] all = [Of(ReleaseKinds.WindowsSetup), Of(ReleaseKinds.WindowsPortable), Of(ReleaseKinds.LinuxDeb), Of(ReleaseKinds.LinuxReaders), Of(ReleaseKinds.LinuxTar)];
        string Match(string folder, bool windows, bool readers) => string.Join(' ', AppUpdate.Matching(all, folder, windows, readers).Select(f => f.Kind));
        Assert.Equal("windows-portable", Match(_folder.Path, true, true));
        File.WriteAllText(Path.Combine(_folder.Path, "Uninstall.exe"), "");
        Assert.Equal("windows-setup", Match(_folder.Path, true, true));
        Assert.Equal("linux-deb linux-readers", Match("/opt/openfieldhub/", false, true));
        Assert.Equal("linux-deb", Match("/opt/openfieldhub/", false, false));
        Assert.Equal("linux-tar", Match("/home/pat/app/", false, true));
    }

    [Theory]
    [InlineData("dark", 1280), InlineData("light", 640)]
    public Task The_window_tells_about_it(string theme, int width) => ViewTests.Session.Dispatch(async () =>
    {
        using var state = AppState.Open(Path.Combine(_folder.Path, "app"), _key);
        App.ApplyTheme(theme);
        state.Save(state.Settings with { AutoSync = false });
        var window = new MainWindow(state) { Width = width, Height = 600 };
        window.Show();
        async Task Settle() { for (var i = 0; i < 12; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Task.Delay(25); } }
        UpdateNotice Notice() => window.GetVisualDescendants().OfType<UpdateNotice>().Single();
        string Words() => string.Join(' ', Notice().GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        await Settle();
        Assert.False(Notice().IsVisible);

        await state.SignInAsync(_address, "pat", "x"); await state.SyncAsync(); await Settle();
        Assert.Contains($"Version 99.1.0 of this app is available. You have {AppUpdate.OwnVersion}.", Words());
        ViewTests.Shot(window, $"{theme}-{width}-update-optional"); ViewTests.AssertFits(window, "optional update");
        Notice().GetVisualDescendants().OfType<Button>().Single(b => (b.Content as TextBlock)?.Text == "Skip this version").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Assert.False(Notice().IsVisible);

        _minimum = SyncClient.Protocol + 1;
        await state.SyncAsync(); await Settle();
        Assert.Contains("too old to sync", Words()); Assert.Contains("Download", Words()); Assert.DoesNotContain("Later", Words());
        ViewTests.Shot(window, $"{theme}-{width}-update-required"); ViewTests.AssertFits(window, "required update");
        window.Close();
        return true;
    }, CancellationToken.None);
}
