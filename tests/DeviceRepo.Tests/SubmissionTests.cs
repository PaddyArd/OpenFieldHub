using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>What people send to a catalogue, what administrators make of it, and ratings.</summary>
public sealed class SubmissionTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _server;

    public SubmissionTests()
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); b.UseSetting("SERVER_MODE", ServerModes.Catalogue);
        });
        foreach (var name in new[] { "ann", "bob" }) _server.Services.GetRequiredService<Accounts>().Add(name, Password, false);
    }

    public void Dispose() { _server.Dispose(); _folder.Dispose(); }

    private Repository Library => _server.Services.GetRequiredService<Repository>();
    private static readonly Viewer Boss = new("boss", true), Ann = new("ann", false), Bob = new("bob", false);
    private static NewSubmission File(InputFile file, string source = TrustStates.Vendor, string? url = null) => new(file.Name, file.Data, source, null, url);
    private static InputFile Pump(int n) => Samples.GsdFile($"EXW{n:X5}.gsd", $"0x{n:X4}", model: "Pump " + n);

    private async Task<HttpClient> Browser(string? user)
    {
        var http = _server.CreateClient();
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        if (user is not null) (await http.PostAsJsonAsync("/api/auth/login", new { userName = user, password = Password })).EnsureSuccessStatusCode();
        return http;
    }

    private static MultipartFormDataContent Form(InputFile? file, params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        if (file is not null) form.Add(new ByteArrayContent(file.Data), "file", file.Name);
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        return form;
    }

    [Fact]
    public async Task A_file_stays_hidden_until_an_administrator_approves_it()
    {
        var (visitor, ann, bob, boss) = (await Browser(null), await Browser("ann"), await Browser("bob"), await Browser("boss"));
        var file = Samples.GsdFile();
        var sha = Identity.Sha256(file.Data);
        var answer = await ann.PostAsync("/api/submissions", Form(file, ("source", "vendor"), ("note", "From their page"), ("url", "https://example.com/pump")));
        var sent = (await answer.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // Not in the library, and by no address for anyone but the administrators, whoever knows the checksum.
        foreach (var http in new[] { visitor, ann, bob, boss }) Assert.Equal(0, (await http.GetFromJsonAsync<JsonElement>("/api/devices")).GetProperty("total").GetInt32());
        foreach (var http in new[] { visitor, ann, bob, boss }) Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/blobs/" + sha)).StatusCode);
        foreach (var http in new[] { ann, bob }) Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync($"/api/submissions/{sent}/file")).StatusCode);
        foreach (var http in new[] { ann, bob }) Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync($"/api/submissions/{sent}/approve", new { })).StatusCode);
        Assert.Equal(0, (await bob.GetFromJsonAsync<JsonElement>("/api/submissions")).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync("/api/submissions/" + sent)).StatusCode);
        Assert.Equal(1, (await ann.GetFromJsonAsync<JsonElement>("/api/submissions")).GetArrayLength());
        Assert.Equal((0, 1), ((await ann.GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("openRequests").GetInt32(), (await boss.GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("openRequests").GetInt32()));

        // Cleaning leaves it alone while it waits. It is only ever something to save.
        for (var day = 1; day < 100; day += 10) Library.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(day));
        var download = await boss.GetAsync($"/api/submissions/{sent}/file");
        Assert.Equal(("attachment", "application/octet-stream"), (download.Content.Headers.ContentDisposition!.DispositionType, download.Content.Headers.ContentType!.MediaType));
        Assert.Equal(file.Data, await download.Content.ReadAsByteArrayAsync());

        (await boss.PostAsJsonAsync($"/api/submissions/{sent}/approve", new { answer = "Thank you" })).EnsureSuccessStatusCode();
        var device = Library.GetDevice(Library.Search(new()).Items.Single().Id);
        var current = device.Lines[0].CurrentId;
        Assert.Equal((TrustStates.Vendor, "ann"), (device.Trust[current].State, device.Lines[0].Revisions[0].Author));
        Assert.Contains(Library.GetAudit(null, 10), e => e is { User: "boss", Action: "approved" } && e.Name!.Contains(file.Name) && e.Name.Contains("ann"));
        Assert.Equal(file.Data, await visitor.GetByteArrayAsync($"/api/revisions/{current}/file"));
        Assert.DoesNotContain("ann", await visitor.GetStringAsync("/api/devices/" + device.Device.Id));
        var said = await ann.GetStringAsync("/api/submissions");
        Assert.Contains("Thank you", said); Assert.Contains(device.Device.Id, said); Assert.DoesNotContain("boss", said);
        // Decided is decided.
        Assert.Equal(HttpStatusCode.NotFound, (await boss.PostAsJsonAsync($"/api/submissions/{sent}/decline", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await boss.GetAsync($"/api/submissions/{sent}/file")).StatusCode);
    }

    [Fact]
    public void What_is_declined_or_taken_back_is_deleted_at_once()
    {
        var (one, two, three) = (Library.Submit(File(Pump(1)), "ann"), Library.Submit(File(Pump(2)), "ann"), Library.Submit(File(Pump(3)), "ann"));
        // Someone else sent the same file, so it has to stay for them.
        var same = Library.Submit(File(Pump(1)), "bob");
        Library.Decline(one.Id, "Not from the vendor", Boss); Library.RemoveSubmission(two.Id, Ann);
        Assert.Equal((true, false, true), (Library.Blobs.Exists(one.Sha256!), Library.Blobs.Exists(two.Sha256!), Library.Blobs.Exists(three.Sha256!)));
        Library.Decline(same.Id, null, Boss);
        Assert.False(Library.Blobs.Exists(one.Sha256!));
        Assert.Equal(("Not from the vendor", (string?)null), Library.GetSubmissions(Ann).Where(s => s.State == SubmissionStates.Declined).Select(s => (s.Answer, s.DecidedBy)).Single());
        Assert.Throws<DeviceRepoException>(() => Library.Approve(three.Id, null, Ann));
        // What the library holds as well stays, whatever becomes of the submission.
        Library.Import([Pump(3)], new());
        Library.Decline(three.Id, null, Boss);
        Assert.True(Library.Blobs.Exists(three.Sha256!));
        // Answers do not stay for ever.
        Library.RemoveUnusedContents(DateTimeOffset.UtcNow.AddDays(400));
        Assert.Empty(Library.GetSubmissions(Boss));
    }

    [Fact]
    public void Nobody_can_send_what_is_no_device_file_or_claim_that_it_was_verified()
    {
        void Refused(NewSubmission sent, string why) => Assert.Contains(why, Assert.Throws<DeviceRepoException>(() => Library.Submit(sent, "ann")).Message);
        Refused(File(Samples.GsdFile(), TrustStates.Verified), "where"); Refused(File(Samples.GsdFile(), TrustStates.Signed), "where"); Refused(File(Samples.GsdFile(), "x"), "where");
        Refused(File(new("setup.exe", Samples.Bytes("MZ"))), "not a device file"); Refused(File(new("page.xml", Samples.Bytes("<html/>"))), "not a device file"); Refused(File(new("a.zip", Samples.Bytes("PK"))), "Unpack");
        Refused(File(new("a.gsd", [])), "empty"); Refused(File(new("pump\u202Edsg.gsd", Samples.GsdFile().Data)), "cannot be seen"); Refused(File(new(new string('a', 300) + ".gsd", Samples.GsdFile().Data)), "file name");
        Refused(File(new("a.gsd", new byte[Repository.MostInSubmission + 1])), "32 MB");
        foreach (var url in new[] { "javascript:alert(1)", "file:///etc/passwd", "https://example.com@evil.example/", "pump" }) Refused(File(Samples.GsdFile(), url: url), "link");
        Refused(new(null, null, null, " ", "https://example.com"), "missing");
        Library.Submit(File(Samples.GsdFile()), "ann"); Refused(File(Samples.GsdFile()), "already sent");
        Library.Import([Pump(7)], new()); Refused(File(Pump(7)), "already has");
        Assert.Equal("Pump 7", Library.Search(new()).Items.Single().Model);
        // Its name is all that is kept of a path.
        Assert.Equal("EXW00009.gsd", Library.Submit(File(Pump(9) with { Name = @"..\..\x/EXW00009.gsd" }), "ann").FileName);
    }

    [Fact]
    public void One_person_cannot_fill_the_list()
    {
        for (var n = 1; n <= Repository.MostWaitingOfOne; n++) Library.Submit(File(Pump(n)), "ann");
        Assert.Contains("waiting", Assert.Throws<DeviceRepoException>(() => Library.Submit(File(Pump(99)), "ann")).Message);
        Assert.False(Library.Blobs.Exists(Identity.Sha256(Pump(99).Data)));
        Library.Submit(new(null, null, null, "Please add pump 100", null), "bob");
        Assert.Equal(21, Library.CountWaitingSubmissions());
    }

    [Fact]
    public async Task People_with_an_account_send_no_more_than_the_address_takes()
    {
        var ann = await Browser("ann");
        // The size is known before the body is read.
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await ann.PostAsync("/api/submissions", new ByteArrayContent(new byte[Repository.MostInSubmission + (1 << 20)]))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await ann.PutAsync("/api/revisions/x/rating", new ByteArrayContent(new byte[1 << 20]))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await ann.PostAsync("/api/export", new ByteArrayContent(new byte[1 << 20]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ann.PostAsync("/api/submissions", new MultipartFormDataContent { { new ByteArrayContent([1]), "a", "a.gsd" }, { new ByteArrayContent([1]), "b", "b.gsd" } })).StatusCode);
        HttpStatusCode last = default;
        for (var n = 0; n < 40 && last != HttpStatusCode.TooManyRequests; n++) last = (await ann.PostAsync("/api/submissions", Form(null, ("note", " ")))).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        (await (await Browser("bob")).PostAsync("/api/submissions", Form(null, ("note", "Pump 5 is missing")))).EnsureSuccessStatusCode();
    }

    [Fact]
    public void Approving_does_not_overrule_what_an_administrator_said()
    {
        var added = Library.Import([Samples.GsdFile()], new())[0];
        // The same file reached the library while it waited, and was verified there.
        var sent = Library.Submit(File(Pump(5), TrustStates.Draft), "ann");
        var other = Library.Import([Pump(5)], new())[0];
        Library.SetTrust([other.RevisionId!], TrustStates.Verified, null, "boss", true);
        Assert.Equal(ImportStatus.Duplicate, Library.Approve(sent.Id, null, Boss)!.Status);
        Assert.Equal(TrustStates.Verified, Library.GetDevice(other.DeviceId!).Trust[other.RevisionId!].State);
        // A new release joins its device and starts without the state of the one before.
        Library.SetTrust([added.RevisionId!], TrustStates.Verified, null, "boss", true);
        var newer = Library.Approve(Library.Submit(File(Samples.GsdFile(extra: "Revision = \"V2\""), TrustStates.Unverified), "ann").Id, null, Boss)!;
        Assert.Equal((added.DeviceId, TrustStates.Unverified), (newer.DeviceId, Library.GetDevice(newer.DeviceId!).Trust[newer.RevisionId!].State));
        // A suggestion adds nothing.
        Assert.Null(Library.Approve(Library.Submit(new(null, null, null, "Pump 8", "https://example.com/8"), "ann").Id, null, Boss));
    }

    [Fact]
    public async Task Everyone_with_an_account_has_one_rating_for_a_file()
    {
        var added = Library.Import([Samples.GsdFile()], new())[0];
        var (visitor, ann, bob) = (await Browser(null), await Browser("ann"), await Browser("bob"));
        var address = $"/api/revisions/{added.RevisionId}/rating";
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PutAsJsonAsync(address, new { value = 5 })).StatusCode);
        foreach (var wrong in new[] { 0, 6, -1 }) Assert.Equal(HttpStatusCode.BadRequest, (await ann.PutAsJsonAsync(address, new { value = wrong })).StatusCode);
        foreach (var value in new[] { 1, 5 }) (await ann.PutAsJsonAsync(address, new { value })).EnsureSuccessStatusCode();
        (await bob.PutAsJsonAsync(address, new { value = 2 })).EnsureSuccessStatusCode();
        async Task<string> Seen(HttpClient http) => (await http.GetFromJsonAsync<JsonElement>("/api/devices/" + added.DeviceId)).GetProperty("ratings").GetRawText();
        string Rated(string mine) => "{\"" + added.RevisionId + "\":{\"average\":3.5,\"count\":2,\"mine\":" + mine + "}}";
        Assert.Equal((Rated("null"), Rated("5"), Rated("2")), (await Seen(visitor), await Seen(ann), await Seen(bob)));
        // It says nothing about where the file comes from, and a changed file starts without any.
        Assert.Equal(TrustStates.Unverified, Library.GetDevice(added.DeviceId!).Trust[added.RevisionId!].State);
        var edited = Library.SaveText(added.RevisionId!, Library.GetText(Library.GetRevision(added.RevisionId!)).Text + "; x\n", "x", "boss");
        Assert.DoesNotContain(edited.Id, await Seen(visitor));

        (await bob.PutAsJsonAsync(address, new { value = (int?)null })).EnsureSuccessStatusCode();
        Assert.Contains("\"count\":1", await Seen(visitor));
        Library.SetDeviceDeleted(added.DeviceId!, true, "boss");
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PutAsJsonAsync(address, new { value = 2 })).StatusCode);
    }

    [Fact]
    public async Task A_removed_user_leaves_no_submissions_or_ratings()
    {
        var added = Library.Import([Samples.GsdFile()], new())[0];
        Library.Rate(added.RevisionId!, 4, "ann"); Library.Rate(added.RevisionId!, 2, "bob");
        var sent = Library.Submit(File(Pump(5)), "ann"); Library.Submit(File(Pump(6)), "bob");
        (await (await Browser("boss")).DeleteAsync("/api/users/Ann")).EnsureSuccessStatusCode();
        Assert.Equal("bob", Assert.Single(Library.GetSubmissions(Boss)).User);
        Assert.False(Library.Blobs.Exists(sent.Sha256!));
        Assert.Equal(new FileRating(2, 1, null), Library.GetRatings(Library.GetDevice(added.DeviceId!), "ann")[added.RevisionId!]);
        Assert.Empty(Library.GetSubmissions(new Viewer("ann", false)));
        Assert.Single(Library.GetSubmissions(Bob));
    }
}
