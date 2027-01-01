using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>Where files come from and what they fit: who may say so, what a signature proves, and that an app cannot claim more.</summary>
public sealed class TrustTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly Repository _repo;
    private WebApplicationFactory<Program>? _server;

    public TrustTests() => _repo = new Repository(_folder["alone"], false);
    public void Dispose() { _repo.Dispose(); _server?.Dispose(); _folder.Dispose(); }

    // ---------------------------------------------------------------- one library

    private static FileTrust Current(Repository repo, string device) => repo.GetDevice(device) is var d ? d.Trust[d.Lines[0].CurrentId] : null!;
    private string Edit(Repository repo, string revision, string text = "; edited\n") => repo.SaveText(revision, repo.GetText(repo.GetRevision(revision)).Text + text, "x", "ann").Id;

    [Fact]
    public void An_edited_file_inherits_nothing_and_the_vendors_keeps_what_was_said()
    {
        var added = _repo.Import([Samples.GsdFile()], new() { Author = "ann" })[0];
        var (device, first) = (added.DeviceId!, added.RevisionId!);
        Assert.Equal((TrustStates.Unverified, null), (Current(_repo, device).State, Current(_repo, device).SetBy));

        Assert.Equal(1, _repo.SetTrust([first], TrustStates.Verified, "Tested on\nthe bench", "boss", true));
        Assert.Equal(0, _repo.SetTrust([first], TrustStates.Verified, "Tested on the bench", "boss", true)); // nothing new
        _repo.SetCompatibility(first, new(null, "V2.1 to V3.4"), "ann");
        var trust = Current(_repo, device);
        Assert.Equal((TrustStates.Verified, "boss", "Tested on the bench"), (trust.State, trust.SetBy, trust.Note));
        Assert.Equal(new Compatibility("DPV0, GSD revision 3", null, null), trust.Bus);
        Assert.Equal(("V2.1 to V3.4", "ann"), (trust.Firmware.Typed, trust.Firmware.TypedBy));

        var edit = Edit(_repo, first);
        trust = _repo.GetDevice(device).Trust[edit];
        Assert.Equal((TrustStates.Draft, null, null, null), (trust.State, trust.SetBy, trust.Note, trust.Firmware.Typed));
        Assert.Equal((TrustStates.Verified, "V2.1 to V3.4"), (Current(_repo, device).State, Current(_repo, device).Firmware.Typed));
        Assert.Contains("not the vendor's", Assert.Throws<DeviceRepoException>(() => _repo.SetTrust([edit], TrustStates.Vendor, null, "boss", true)).Message);

        // An administrator may release an edited file too.
        _repo.SetTrust([edit], TrustStates.Verified, null, "boss", true);
        Assert.Equal(TrustStates.Verified, _repo.GetDevice(device).Trust[edit].State);
    }

    [Fact]
    public void Only_administrators_set_change_or_remove_verified()
    {
        var added = _repo.Import([Samples.GsdFile()], new())[0]; string[] file = [added.RevisionId!];
        Assert.Throws<DeviceRepoException>(() => _repo.SetTrust(file, TrustStates.Verified, null, "ann", false));
        foreach (var state in new[] { TrustStates.Vendor, TrustStates.Draft, TrustStates.Unverified })
        {
            _repo.SetTrust(file, state, null, "ann", false);
            Assert.Equal(state, Current(_repo, added.DeviceId!).State);
        }
        _repo.SetTrust(file, TrustStates.Verified, null, "boss", true);
        foreach (var state in new[] { TrustStates.Vendor, TrustStates.Unverified }) Assert.Throws<DeviceRepoException>(() => _repo.SetTrust(file, state, null, "ann", false));
        Assert.Throws<DeviceRepoException>(() => _repo.SetTrust(file, TrustStates.Verified, "Other reason", "ann", false));
        // The states that follow from a check, and nonsense, cannot be chosen by anyone.
        foreach (var state in new[] { TrustStates.Signed, TrustStates.Broken, "nonsense", "", null }) Assert.Throws<DeviceRepoException>(() => _repo.SetTrust(file, state, null, "boss", true));
        Assert.Throws<DeviceRepoException>(() => _repo.SetTrust(file, TrustStates.Vendor, new string('x', 201), "boss", true));
        Assert.Throws<NotFoundException>(() => _repo.SetTrust([file[0], new string('0', 32)], TrustStates.Vendor, null, "boss", true));
        Assert.Equal(TrustStates.Verified, Current(_repo, added.DeviceId!).State); // all or nothing
    }

    [Fact]
    public void The_search_the_lists_and_projects_show_the_state()
    {
        var me = new Viewer(null, false);
        var pump = _repo.Import([Samples.GsdFile()], new())[0]; var drive = _repo.Import([Samples.Eds()], new())[0];
        _repo.SetDeviceTrust([pump.DeviceId!], TrustStates.Vendor, "From the vendor's site", "ann", false);
        Assert.Equal([pump.DeviceId!], _repo.Search(new() { Trust = [TrustStates.Vendor] }).Items.Select(d => d.Id));
        Assert.Equal(2, _repo.Search(new() { Trust = [TrustStates.Vendor, TrustStates.Unverified] }).Total);
        Assert.Equal([(TrustStates.Vendor, 1), (TrustStates.Unverified, 1)], _repo.GetFacets(new()).Trust.Select(f => (f.Value, f.Count)));
        Assert.Equal([TrustStates.Vendor], _repo.Search(new() { Trust = [TrustStates.Vendor] }).Items[0].Trust);

        var project = _repo.CreateProject(new() { Name = "Line" }, me).Id;
        _repo.AddRevisionsToProject(project, [pump.RevisionId!, drive.RevisionId!], me);
        var newer = Edit(_repo, pump.RevisionId!);
        // The project keeps the file it has, with the state of that file.
        Assert.Equal([TrustStates.Vendor, TrustStates.Unverified], _repo.GetProject(project, me).Files.OrderBy(f => f.Device!.Format == FormatCodes.Eds).Select(f => f.Trust!.State));
        Assert.Equal(TrustStates.Draft, _repo.GetDevice(pump.DeviceId!).Trust[newer].State);

        _repo.SetCompatibility(drive.RevisionId!, new("CIP, common spec", null), "ann");
        var zip = new MemoryStream(); _repo.Export([pump.DeviceId!, drive.DeviceId!], zip, new() { AllRevisions = true });
        using var archive = new System.IO.Compression.ZipArchive(zip);
        using var reader = new StreamReader(archive.GetEntry("contents.csv")!.Open());
        var lines = reader.ReadToEnd().Split("\r\n");
        Assert.EndsWith("Source,Signature,Bus revision,Firmware,Community version,Edited from", lines[0]);
        Assert.Contains(lines, l => l.Contains("Vendor, Unsigned")); Assert.Contains(lines, l => l.Contains("Community Draft"));
        Assert.Contains(lines, l => l.Contains("CIP, common spec (typed in)"));
        Assert.Contains(lines, l => l.Contains("Community Draft") && l.Contains(",1.0,V"));
    }

    [Fact]
    public void Compatibility_is_read_from_the_file_where_it_says_so_and_can_be_cleared()
    {
        FileTrust Add(InputFile file) => Current(_repo, _repo.Import([file], new())[0].DeviceId!);
        Assert.Equal("GSDML V2.35", Add(Samples.Gsdml()).Bus.Stated);
        Assert.Equal("IO-Link V1.1", Add(new(Samples.Iodd().Name, Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Samples.Iodd().Data).Replace("</ProfileBody>", "<CommNetworkProfile iolinkRevision=\"V1.1\"/></ProfileBody>")))).Bus.Stated);
        Assert.StartsWith("Device revision ", Add(Samples.Eds()).Firmware.Stated);
        // A date of the file is not a firmware.
        Assert.Null(Add(Samples.Gsdml(date: "20240202", model: "Other")).Firmware.Stated);

        var added = _repo.Import([Samples.GsdFile()], new())[0];
        _repo.SetCompatibility(added.RevisionId!, new("DP-V1", "V3"), "ann"); _repo.SetCompatibility(added.RevisionId!, new("", null), "ann");
        var trust = Current(_repo, added.DeviceId!);
        Assert.Equal((null, "V3"), (trust.Bus.Typed, trust.Firmware.Typed));
    }

    // ---------------------------------------------------------------- signatures

    [Fact]
    public void A_signature_must_cover_the_whole_unchanged_package()
    {
        using var vendor = SignedPackages.Certificate("Example Works GmbH"); using var stranger = SignedPackages.Certificate("Stranger");
        var good = SignedPackages.Gsdx(vendor);
        (SignatureFinding, string) Check(InputFile file) { var r = PackageSignature.Check(file.Data); return (r.Finding, r.Text); }
        SignatureFinding Changed(Func<string, string, string?> change, params (string, string)[] more) => PackageSignature.Check(SignedPackages.Change(good, change, more).Data).Finding;

        var result = PackageSignature.Check(good.Data);
        Assert.Equal((SignatureFinding.Whole, SignedPackages.Fingerprint(vendor), "Example Works GmbH"), (result.Finding, result.Signer, result.Name));
        Assert.Equal(SignatureFinding.Whole, Changed((_, t) => t)); // packed again, but the same contents
        Assert.Equal(SignatureFinding.None, Check(SignedPackages.Gsdx(null)).Item1);

        Assert.Equal((SignatureFinding.Broken, SignedPackages.Inner + " was changed after signing."), Check(SignedPackages.Change(good, (n, t) => n == SignedPackages.Inner ? t.Replace("Valve", "Pump") : t)));
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == SignedPackages.Inner ? null : t));
        // The checksum in the list is made to match, but then the list itself no longer does.
        var digest = Convert.ToBase64String(SHA256.HashData(Samples.Gsdml().Data)); var other = Encoding.UTF8.GetString(Samples.Gsdml().Data).Replace("Valve", "Pump");
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == SignedPackages.Inner ? other : n == SignedPackages.SignaturePart ? t.Replace(digest, Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(other)))) : t));
        // Someone else's certificate in place of the vendor's.
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == SignedPackages.SignaturePart ? t.Replace(Convert.ToBase64String(vendor.RawData), Convert.ToBase64String(stranger.RawData)) : t));
        // The type of the file, its way into the package, and a second list outside the signed one or with the same id.
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == "[Content_Types].xml" ? t.Replace("application/xml", "text/plain") : t));
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == "_rels/.rels" ? t.Replace("example.com/gsdml", "example.com/other") : t));
        const string fake = "<Object Id=\"{0}\"><Manifest><Reference URI=\"/extra.xml\"><DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/><DigestValue>{1}</DigestValue></Reference></Manifest></Object></Signature>";
        foreach (var id in new[] { "other", "idPackageObject" })
        {
            var text = string.Format(fake, id, Convert.ToBase64String(SHA256.HashData("<x/>"u8)));
            Assert.True(Changed((n, t) => n == SignedPackages.SignaturePart ? t.Replace("</Signature>", text) : t, ("extra.xml", "<x/>")) is SignatureFinding.Partial or SignatureFinding.Broken, id);
        }
        // Added files, also under a name that is there already.
        Assert.Equal((SignatureFinding.Partial, "Signed by Example Works GmbH, but extra.xml is not covered by the signature."), Check(SignedPackages.Change(good, (_, t) => t, ("extra.xml", "<x/>"))));
        Assert.Equal(SignatureFinding.Partial, Check(SignedPackages.Gsdx(vendor, unsigned: "readme.xml")).Item1);
        Assert.Equal(SignatureFinding.Broken, Changed((_, t) => t, (SignedPackages.Inner, other)));
        Assert.Equal(SignatureFinding.Broken, Changed((_, t) => t, (SignedPackages.Inner.ToUpperInvariant(), other)));
        // Taking the way to the signature out does not make it an unsigned package.
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == "_rels/.rels" ? System.Text.RegularExpressions.Regex.Replace(t, "<Relationship Id=\"rSig\"[^>]*>", "") : t));
        // An approval by a registration authority says nothing about the vendor.
        Assert.Equal(SignatureFinding.Partial, Check(SignedPackages.Gsdx(vendor, approval: true)).Item1);
        // A good signature of a kind that is not known here, such as ECDSA, is no proof, but not a broken one either.
        Assert.Equal(SignatureFinding.Partial, Changed((n, t) => n == SignedPackages.SignaturePart ? t.Replace("xmldsig-more#rsa-sha256", "xmldsig-more#ecdsa-sha256") : t));
        // Rubbish does not stop anything.
        Assert.Equal(SignatureFinding.Broken, PackageSignature.Check([1, 2, 3]).Finding);
        Assert.Equal(SignatureFinding.Broken, Changed((n, t) => n == SignedPackages.SignaturePart ? "<!DOCTYPE x [<!ENTITY a \"b\">]><x>&a;</x>" : t));
    }

    [Fact]
    public void A_package_is_vendor_signed_only_once_its_signer_is_trusted()
    {
        using var vendor = SignedPackages.Certificate("Example Works GmbH"); using var other = SignedPackages.Certificate("Example Works GmbH");
        var package = SignedPackages.Gsdx(vendor);
        var added = _repo.Import([package], new() { Author = "ann" })[0]; var device = added.DeviceId!;
        Assert.Equal((TrustStates.Unverified, SignatureMarks.Unknown), (Current(_repo, device).State, Current(_repo, device).Signature));
        _repo.SetTrust([added.RevisionId!], TrustStates.Vendor, null, "ann", false);
        Assert.Equal(TrustStates.Vendor, Current(_repo, device).State);

        _repo.TrustSigner(SignedPackages.Fingerprint(vendor), "boss");
        Assert.Equal((TrustStates.Signed, null), (Current(_repo, device).State, Current(_repo, device).SetBy));
        Assert.Equal([TrustStates.Signed], _repo.Search(new()).Items[0].Trust);
        Assert.Equal(("Example Works GmbH", "boss"), Assert.Single(_repo.GetSigners()) is var s ? (s.Name, s.AddedBy) : default);
        // A verified file is still found by its signature.
        _repo.SetTrust([added.RevisionId!], TrustStates.Verified, null, "boss", true);
        Assert.Equal((TrustStates.Verified, 1), (Current(_repo, device).State, _repo.Search(new() { Trust = [TrustStates.Signed] }).Total));

        // The next file of that signer counts at once. The same name on another certificate does not.
        string Next(InputFile file) { var r = _repo.Import([file], new())[0]; return _repo.GetDevice(r.DeviceId!).Trust[r.RevisionId!].State; }
        Assert.Equal(TrustStates.Signed, Next(SignedPackages.Gsdx(vendor, model: "Valve 2")));
        Assert.Equal(TrustStates.Unverified, Next(SignedPackages.Gsdx(other, model: "Valve 3")));

        // Nobody can overrule a broken signature, not even by what was said about the good file.
        var broken = _repo.Import([SignedPackages.Change(package, (n, t) => n == SignedPackages.Inner ? t.Replace("Valve", "Pump") : t)], new())[0];
        Assert.Equal(TrustStates.Broken, _repo.GetDevice(broken.DeviceId!).Trust[broken.RevisionId!].State);
        Assert.Throws<DeviceRepoException>(() => _repo.SetTrust([broken.RevisionId!], TrustStates.Verified, null, "boss", true));
        _repo.SetTrust([broken.RevisionId!], TrustStates.Vendor, null, "boss", true);
        Assert.Equal(TrustStates.Broken, _repo.GetDevice(broken.DeviceId!).Trust[broken.RevisionId!].State);

        _repo.DistrustSigner(SignedPackages.Fingerprint(vendor), "boss");
        Assert.Empty(_repo.Search(new() { Trust = [TrustStates.Signed] }).Items);
        Assert.Throws<NotFoundException>(() => _repo.TrustSigner(new string('0', 64), "boss"));
    }

    [Fact]
    public void An_older_library_gets_honest_states()
    {
        using var vendor = SignedPackages.Certificate("Example Works GmbH");
        string plain, edited, edit, package;
        using (var old = new Repository(_folder["old"], false))
        {
            plain = old.Import([Samples.Eds()], new())[0].DeviceId!; package = old.Import([SignedPackages.Gsdx(vendor)], new())[0].DeviceId!;
            var gsd = old.Import([Samples.GsdFile()], new())[0]; edited = gsd.DeviceId!; edit = Edit(old, gsd.RevisionId!);
        }
        using (var db = new SqliteConnection($"Data Source={Path.Combine(_folder["old"], "library.db")};Pooling=False"))
        {
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "ALTER TABLE revisions DROP COLUMN community_major; ALTER TABLE revisions DROP COLUMN community_minor; ALTER TABLE revisions DROP COLUMN community_base; ALTER TABLE project_items DROP COLUMN installed; ALTER TABLE project_version_files DROP COLUMN installed; DROP TABLE marks; ALTER TABLE devices DROP COLUMN trust; INSERT INTO meta VALUES ('sync_cursor', '7'); PRAGMA user_version = 4"; c.ExecuteNonQuery();
        }
        using var repo = new Repository(_folder["old"], false);
        Assert.Equal((TrustStates.Unverified, TrustStates.Draft), (Current(repo, plain).State, repo.GetDevice(edited).Trust[edit].State));
        Assert.Equal((TrustStates.Unverified, SignatureMarks.Unknown), (Current(repo, package).State, Current(repo, package).Signature));
        // The list goes by the current file, which is the vendor's.
        Assert.Equal(3, repo.Search(new() { Trust = [TrustStates.Unverified] }).Total);
        Assert.Equal([edited], repo.Search(new() { ModifiedOnly = true }).Items.Select(d => d.Id));
        Assert.Null(repo.GetSetting("sync_cursor")); // so that an app gets what the server knew before
    }

    // ---------------------------------------------------------------- the server

    private WebApplicationFactory<Program> Server(string folder = "server")
    {
        _server?.Dispose();
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b => { b.UseSetting("DATA_DIR", _folder[folder]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); });
        var accounts = _server.Services.GetRequiredService<Accounts>();
        try { foreach (var name in new[] { "ann", "bob" }) accounts.Add(name, Password, false); } catch (DeviceRepoException) { }
        return _server;
    }
    private Repository Library => _server!.Services.GetRequiredService<Repository>();

    private async Task<HttpClient> Browser(string? user)
    {
        var http = _server!.CreateClient(new() { AllowAutoRedirect = false }); http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        if (user is not null) (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    private async Task<SyncReport> Sync(Repository app, string user)
    {
        using var signIn = new SyncClient("http://localhost/", null, _server!.Server.CreateHandler());
        using var client = new SyncClient("http://localhost/", (await signIn.SignInAsync(user, Password, "PC of " + user)).Token, _server.Server.CreateHandler());
        return await client.SyncAsync(app);
    }

    private static Mark Say(Revision r, string kind, string value, string? by) =>
        new() { Id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"mark|{kind}|{r.DeviceId}|{r.Sha256}")))[..32], DeviceId = r.DeviceId, Sha256 = r.Sha256, Kind = kind, Value = value, SetBy = by, SetAt = DateTimeOffset.UtcNow };

    [Fact]
    public async Task On_the_web_page_each_level_sets_what_it_may()
    {
        Server(); Library.AllowsVisitors = true;
        using var vendor = SignedPackages.Certificate("Example Works GmbH");
        var added = Library.Import([SignedPackages.Gsdx(vendor)], new() { Author = "ann" })[0]; var file = added.RevisionId!;
        var (visitor, ann, boss) = (await Browser(null), await Browser("ann"), await Browser("boss"));
        async Task<HttpStatusCode> Set(HttpClient http, string state, string? note = null) => (await http.PostAsJsonAsync("/api/trust", new { revisionIds = new[] { file }, state, note })).StatusCode;

        Assert.Equal(HttpStatusCode.Unauthorized, await Set(visitor, TrustStates.Vendor));
        Assert.Equal(HttpStatusCode.OK, await Set(ann, TrustStates.Vendor, "Zanzibar"));
        Assert.Equal(HttpStatusCode.BadRequest, await Set(ann, TrustStates.Verified)); Assert.Equal(HttpStatusCode.BadRequest, await Set(ann, TrustStates.Signed)); Assert.Equal(HttpStatusCode.BadRequest, await Set(boss, TrustStates.Signed));
        (await ann.PostAsJsonAsync($"/api/revisions/{file}/compatibility", new { firmware = "V2" })).EnsureSuccessStatusCode();

        // Visitors see the state, but not who set it and why.
        var said = await visitor.GetStringAsync("/api/devices/" + added.DeviceId);
        Assert.Contains("\"vendor\"", said); Assert.Contains("V2", said); Assert.DoesNotContain("Zanzibar", said); Assert.DoesNotContain("\"ann\"", said);
        Assert.Contains("Zanzibar", await ann.GetStringAsync("/api/devices/" + added.DeviceId));
        Assert.Equal(1, (await visitor.GetFromJsonAsync<JsonElement>("/api/devices?trust=vendor")).GetProperty("total").GetInt32());

        Assert.Equal(HttpStatusCode.OK, await Set(boss, TrustStates.Verified));
        Assert.Equal(HttpStatusCode.BadRequest, await Set(ann, TrustStates.Unverified));
        var signer = "/api/signers/" + SignedPackages.Fingerprint(vendor);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.PostAsync(signer, null)).StatusCode);
        (await boss.PostAsync(signer, null)).EnsureSuccessStatusCode(); (await boss.DeleteAsync(signer)).EnsureSuccessStatusCode();
        var trail = Library.GetAudit(null, 100).Where(e => e.Action != "added").Select(e => (e.User, e.Action, e.Name!.Split(": ")[^1])).ToList();
        Assert.Equal([("boss", "stopped trusting a signer"), ("boss", "trusted a signer"), ("boss", "marked"), ("ann", "marked"), ("ann", "marked")], trail.Select(t => (t.User, t.Action)));
        Assert.Equal(["Internal Verified", "firmware V2", "Vendor, Unsigned"], trail.Skip(2).Select(t => t.Item3));
    }

    [Fact]
    public async Task What_is_said_in_one_app_reaches_the_others_and_the_later_change_stands()
    {
        Server();
        using var one = new Repository(_folder["one"], false); using var two = new Repository(_folder["two"], false);
        var added = one.Import([Samples.GsdFile()], new())[0]; var (device, file) = (added.DeviceId!, added.RevisionId!);
        one.SetTrust([file], TrustStates.Vendor, "Site", "ann", false); one.SetCompatibility(file, new(null, "V2"), "ann");
        Assert.Empty((await Sync(one, "ann")).Warnings); Assert.Equal(0, one.CountUnsent());
        await Sync(two, "bob");
        Assert.Equal((TrustStates.Vendor, "ann", "Site", "V2"), Current(two, device) is var t ? (t.State, t.SetBy, t.Note, t.Firmware.Typed) : default);
        Assert.Equal([TrustStates.Vendor], two.Search(new()).Items[0].Trust);

        one.SetTrust([file], TrustStates.Unverified, null, "ann", false); await Task.Delay(20); two.SetTrust([file], TrustStates.Draft, null, "bob", false);
        await Sync(two, "bob"); await Sync(one, "ann"); await Sync(two, "bob");
        foreach (var repo in new[] { one, two, Library }) Assert.Equal((TrustStates.Draft, "bob"), (Current(repo, device).State, Current(repo, device).SetBy));

        // An administrator verifies in the app, and the others see it.
        one.SetTrust([file], TrustStates.Verified, null, "boss", true);
        Assert.Empty((await Sync(one, "boss")).Warnings); await Sync(two, "bob");
        Assert.Equal((TrustStates.Verified, "boss"), (Current(two, device).State, Current(two, device).SetBy));
    }

    [Fact]
    public async Task An_app_cannot_claim_more_than_its_user_may()
    {
        Server();
        using var app = new Repository(_folder["one"], false);
        var added = app.Import([Samples.GsdFile()], new())[0]; var (device, file) = (added.DeviceId!, added.RevisionId!);
        // An app that was changed to allow it, or whose user was an administrator when it was set.
        app.SetTrust([file], TrustStates.Verified, null, "ann", true);
        Assert.Contains("administrator", Assert.Single((await Sync(app, "ann")).Warnings));
        Assert.Equal((TrustStates.Unverified, TrustStates.Unverified, 0), (Current(Library, device).State, Current(app, device).State, app.CountUnsent()));
        Assert.Empty((await Sync(app, "ann")).Warnings);

        // Set by one person and sent by an administrator who does not vouch for it.
        app.SetTrust([file], TrustStates.Verified, null, "ann", true);
        Assert.Contains("by ann and not by you", Assert.Single((await Sync(app, "boss")).Warnings));
        Assert.Equal((TrustStates.Unverified, TrustStates.Unverified), (Current(Library, device).State, Current(app, device).State));

        // What an administrator verified cannot be taken away either.
        Library.SetTrust([file], TrustStates.Verified, "Bench", "boss", true); await Sync(app, "ann");
        app.SetTrust([file], TrustStates.Draft, null, "ann", true);
        Assert.Single((await Sync(app, "ann")).Warnings);
        foreach (var repo in new[] { app, Library }) Assert.Equal((TrustStates.Verified, "boss", "Bench"), Current(repo, device) is var t ? (t.State, t.SetBy, t.Note) : default);
    }

    [Fact]
    public async Task Forged_marks_are_refused()
    {
        Server();
        using var vendor = SignedPackages.Certificate("Example Works GmbH");
        var file = Library.GetRevision(Library.Import([SignedPackages.Gsdx(vendor)], new())[0].RevisionId!);
        var (ann, boss) = (await Browser("ann"), await Browser("boss"));
        async Task Refused(HttpClient http, Mark mark)
        {
            var answer = await http.PostAsJsonAsync("/api/sync/push", new SyncBatch { Marks = [mark] });
            if (answer.IsSuccessStatusCode) Assert.NotEmpty((await answer.Content.ReadFromJsonAsync<PushResponse>())!.Rejected); else Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.Equal((TrustStates.Unverified, SignatureMarks.Unknown), (Current(Library, file.DeviceId).State, Current(Library, file.DeviceId).Signature));
        }
        await Refused(boss, Say(file, MarkKinds.Signature, SignatureMarks.Trusted, "boss"));
        await Refused(ann, Say(file, MarkKinds.Trust, TrustStates.Verified, "ann"));
        await Refused(ann, Say(file, MarkKinds.Trust, TrustStates.Verified, "boss"));
        await Refused(boss, Say(file, MarkKinds.Trust, TrustStates.Verified, "ann"));
        await Refused(boss, Say(file, MarkKinds.Trust, TrustStates.Signed, "boss"));
        await Refused(boss, Say(file, MarkKinds.Trust, "nonsense", "boss"));
        await Refused(ann, Say(file, MarkKinds.Trust, TrustStates.Verified, "ann") with { Kind = MarkKinds.Bus });
        await Refused(boss, Say(file, MarkKinds.Bus, new string('x', 201), "boss"));
        await Refused(boss, Say(file with { Sha256 = new string('0', 64) }, MarkKinds.Trust, TrustStates.Verified, "boss"));
        // Whoever sends it is the one who said it, and not in the future.
        (await ann.PostAsJsonAsync("/api/sync/push", new SyncBatch { Marks = [Say(file, MarkKinds.Trust, TrustStates.Vendor, "boss") with { SetAt = DateTimeOffset.UtcNow.AddYears(5) }] })).EnsureSuccessStatusCode();
        var trust = Current(Library, file.DeviceId);
        Assert.Equal((TrustStates.Vendor, "ann"), (trust.State, trust.SetBy)); Assert.True(trust.SetAt < DateTimeOffset.UtcNow.AddMinutes(10));
    }

    [Fact]
    public async Task The_server_decides_which_signers_count_for_everyone()
    {
        Server();
        using var vendor = SignedPackages.Certificate("Example Works GmbH");
        using var app = new Repository(_folder["one"], false);
        var device = app.Import([SignedPackages.Gsdx(vendor)], new())[0].DeviceId!;
        // Trusted in the app only, before it had a server.
        app.TrustSigner(SignedPackages.Fingerprint(vendor), null);
        Assert.Equal(TrustStates.Signed, Current(app, device).State);
        await Sync(app, "ann"); await Sync(app, "ann");
        Assert.Equal((TrustStates.Unverified, TrustStates.Unverified), (Current(Library, device).State, Current(app, device).State));
        Library.TrustSigner(SignedPackages.Fingerprint(vendor), "boss"); await Sync(app, "ann");
        Assert.Equal((TrustStates.Signed, 0), (Current(app, device).State, app.CountUnsent()));

        // Another server knows nothing about what the first one trusted or verified, but gets what this person typed.
        var gsd = app.Import([Samples.GsdFile()], new())[0]; await Sync(app, "ann");
        Library.SetTrust([gsd.RevisionId!], TrustStates.Verified, null, "boss", true); await Sync(app, "ann");
        Assert.Equal(TrustStates.Verified, Current(app, gsd.DeviceId!).State);
        app.SetCompatibility(gsd.RevisionId!, new("DP-V1", null), "ann");
        Server("server-2");
        await Sync(app, "ann"); await Sync(app, "ann");
        foreach (var repo in new[] { app, Library })
        {
            Assert.Equal((TrustStates.Unverified, TrustStates.Unverified), (Current(repo, device).State, Current(repo, gsd.DeviceId!).State));
            Assert.Equal("DP-V1", Current(repo, gsd.DeviceId!).Bus.Typed);
        }
    }
}
