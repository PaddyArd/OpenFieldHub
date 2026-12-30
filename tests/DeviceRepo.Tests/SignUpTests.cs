using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceRepo.Tests;

/// <summary>People who make their own accounts, with a mail or with another service.</summary>
public sealed class SignUpTests : IDisposable
{
    private const string Password = "correct horse battery", Site = "https://files.example.com/repo";
    private readonly TempFolder _folder = new();
    private readonly Mailbox _mails = new();
    private readonly Service _service = new();
    private WebApplicationFactory<Program>? _server;

    public void Dispose() { _server?.Dispose(); _folder.Dispose(); }

    private sealed class Mailbox : IMailer
    {
        public readonly Channel<(string To, string Subject, string Text)> Sent = Channel.CreateUnbounded<(string, string, string)>();
        public Task Send(string to, string subject, string text, CancellationToken stop) { Sent.Writer.TryWrite((to, subject, text)); return Task.CompletedTask; }
        public async Task<(string To, string Subject, string Text)> Next() { using var limit = new CancellationTokenSource(10_000); return await Sent.Reader.ReadAsync(limit.Token); }
        public async Task<string> Token(string page) => Regex.Match((await Next()).Text, Regex.Escape(Site) + "/#/" + page + "/([0-9a-f]{64})\n").Groups[1].Value;
    }

    /// <summary>Stands in for Google, Microsoft and GitHub.</summary>
    private sealed class Service : HttpMessageHandler
    {
        public string Token = """{"access_token":"secret-access"}""", User = """{"sub":"42","email":"boss@example.com"}""";
        public readonly List<(string Url, string Body, string? Bearer)> Asked = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Asked.Add((request.RequestUri!.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(stop), request.Headers.Authorization?.ToString()));
            return new(HttpStatusCode.OK) { Content = new StringContent(request.Method == HttpMethod.Post ? Token : User, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly (string, string)[] Everything =
    [
        ("SIGN_UP", "on"), ("PUBLIC_URL", Site + "/"), ("SMTP_HOST", "mail.example.com"), ("MAIL_FROM", "files@example.com"), ("GOOGLE_CLIENT_ID", "g-id"), ("GOOGLE_CLIENT_SECRET", "g-secret"),
        ("GITHUB_CLIENT_ID", "h-id"), ("GITHUB_CLIENT_SECRET", "h-secret"),
    ];

    private void Start(string mode = ServerModes.Catalogue, params (string Key, string Value)[] settings)
    {
        _server?.Dispose();
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", Password); b.UseSetting("SERVER_MODE", mode);
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IMailer>(_mails);
                s.AddHttpClient<ProviderClient>().ConfigurePrimaryHttpMessageHandler(() => _service);
            });
        });
    }

    private Accounts People => _server!.Services.GetRequiredService<Accounts>();

    private HttpClient Browser()
    {
        var http = _server!.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-DeviceRepo", "1");
        return http;
    }

    private static Task<HttpResponseMessage> Post(HttpClient http, string path, object body) => http.PostAsJsonAsync("/api/auth/" + path, body);
    private static async Task<string> Error(HttpResponseMessage answer) => (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    private static async Task<string?> Me(HttpClient http) => (await http.GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("userName").GetString();

    private static async Task<string> Away(HttpClient http, string service)
    {
        var start = await http.GetAsync("/api/auth/with/" + service);
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        return Regex.Match(start.Headers.Location!.Query, "state=([0-9a-f]+)").Groups[1].Value;
    }

    private static async Task<string> Return(HttpClient http, string service, string state, string code = "code") =>
        (await http.GetAsync($"/api/auth/with/{service}/return?code={code}&state={state}")).Headers.Location!.ToString();

    [Theory]
    [InlineData(ServerModes.Workspace)]
    [InlineData(ServerModes.Catalogue)]
    public async Task Nobody_can_sign_up_unless_the_settings_say_so(string mode)
    {
        Start(mode);
        var http = Browser();
        var options = await http.GetFromJsonAsync<JsonElement>("/api/auth/options");
        Assert.False(options.GetProperty("signUp").GetBoolean()); Assert.Equal(0, options.GetProperty("providers").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await Post(http, "signup", new { email = "ann@example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(http, "forgot", new { email = "ann@example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(http, "join", new { token = People.Begin(new Pending(Pending.Mail, "ann@example.com")), userName = "ann", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/auth/with/google")).StatusCode);
    }

    [Fact]
    public async Task Someone_signs_up_with_a_confirmed_address()
    {
        Start(settings: Everything);
        var http = Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await Post(http, "signup", new { email = "ann@example.com" })).StatusCode);
        var token = await _mails.Token("join");
        Assert.DoesNotContain(People.List(), u => u.UserName != "boss");
        // Whatever is wrong with the name or the password, the link stays good.
        foreach (var name in new[] { "", "ab", "Admin", "BOSS", "ann smith", "а" + "nn", "-ann" }) Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, "join", new { token, userName = name, password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, "join", new { token, userName = "ann", password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(http, "join", new { token, userName = "ann", password = Password })).StatusCode);
        Assert.Equal("ann", await Me(http));
        var ann = People.List().Single(u => u.UserName == "ann");
        Assert.Equal((false, "ann@example.com"), (ann.IsAdmin, ann.SignedUpWith));
        Assert.Equal(HttpStatusCode.OK, (await Post(Browser(), "login", new { userName = "ann", password = Password })).StatusCode);

        // The link works once. A second sign-up gets the same answer, and only the owner of the address learns more.
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "join", new { token, userName = "ann2", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(http, "signup", new { email = "Ann@Example.com" })).StatusCode);
        var second = await _mails.Next();
        Assert.Contains("already have an account", second.Text); Assert.DoesNotContain("/#/join/", second.Text);
        // In a catalogue the new user sees what a visitor sees.
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/audit")).StatusCode);
    }

    [Fact]
    public async Task Two_links_for_one_address_make_one_account()
    {
        Start(settings: Everything);
        var http = Browser();
        await Post(http, "signup", new { email = "ann@example.com" }); await Post(http, "signup", new { email = "ann@example.com" });
        var (first, second) = (await _mails.Token("join"), await _mails.Token("join"));
        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.OK, (await Post(http, "join", new { token = second, userName = "ann", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, "join", new { token = first, userName = "anna", password = Password })).StatusCode);
        Assert.Throws<DeviceRepoException>(() => People.Join(People.Begin(new Pending(Pending.Mail, "ann@example.com")), "anna", Password));
    }

    private static readonly (string, string)[] Approval = [.. Everything.Where(s => s.Item1 != "SIGN_UP"), ("SIGN_UP", "approval"), ("PRIVACY_URL", "https://example.com/privacy")];

    private async Task<HttpClient> Boss() { var http = Browser(); (await Post(http, "login", new { userName = "boss", password = Password })).EnsureSuccessStatusCode(); return http; }

    [Theory]
    [InlineData(ServerModes.Workspace)]
    [InlineData(ServerModes.PrivateCatalogue)]
    public async Task Someone_with_a_mail_waits_until_an_administrator_approves(string mode)
    {
        Start(mode, Approval);
        var http = Browser();
        var options = await http.GetFromJsonAsync<JsonElement>("/api/auth/options");
        Assert.True(options.GetProperty("signUp").GetBoolean() && options.GetProperty("approval").GetBoolean()); Assert.Equal("https://example.com/privacy", options.GetProperty("privacy").GetString());
        await Post(http, "signup", new { email = "ann@example.com" });
        var token = await _mails.Token("join");
        foreach (var about in new[] { null, " ", new string('x', 201), "\u200b\u200b\u200b" }) Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, "join", new { token, userName = "ann", password = Password, about })).StatusCode);
        var joined = await Post(http, "join", new { token, userName = "ann", password = Password, about = "Ann\nfrom Example" });
        Assert.True((await joined.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("waiting").GetBoolean());
        Assert.False(joined.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.Contains("devicerepo=")));

        // No way leads in: not this browser, not the password, not the app, not a mailed link.
        Assert.Null(await Me(http));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/devices")).StatusCode);
        var refused = await Post(Browser(), "login", new { userName = "ann", password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode); Assert.Contains("approve", await Error(refused));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Browser(), "login", new { userName = "ann", password = "a wrong password" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(Browser(), "token", new { userName = "ann", password = Password, computerName = "PC" })).StatusCode);
        await Post(Browser(), "forgot", new { email = "ann@example.com" });
        await Post(Browser(), "signup", new { email = "ANN@example.com" });
        var mail = await _mails.Next();
        Assert.Contains("already did", mail.Text); Assert.DoesNotContain("/#/", mail.Text);
        // Nobody else gets the name or a second place.
        Assert.Contains("is taken", await Error(await Post(Browser(), "join", new { token = People.Begin(new Pending(Pending.Mail, "eve@example.com")), userName = "Ann", password = Password, about = "Eve" })));
        Assert.Throws<DeviceRepoException>(() => People.Join(People.Begin(new Pending(Pending.Mail, "ann@example.com")), "ann2", Password, "Ann"));
        Assert.Throws<DeviceRepoException>(() => People.Add("ANN", Password, true));
        Assert.DoesNotContain(People.List(), u => u.UserName == "ann");

        // It waits on after a restart, also if approval is not needed any more.
        Start(mode, Everything);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(Browser(), "login", new { userName = "ann", password = Password })).StatusCode);
        var boss = await Boss();
        Assert.Equal(1, (await boss.GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("waitingSignUps").GetInt32());
        Assert.Equal(0, (await Browser().GetFromJsonAsync<JsonElement>("/api/info")).GetProperty("waitingSignUps").GetInt32());
        var waiting = (await boss.GetFromJsonAsync<List<WaitingSignUp>>("/api/sign-ups"))!.Single();
        Assert.Equal(("ann", "ann@example.com", "Ann from Example"), (waiting.UserName, waiting.SignedUpWith, waiting.About));
        Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsync($"/api/sign-ups/{waiting.Id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await boss.PostAsync($"/api/sign-ups/{waiting.Id}/approve", null)).StatusCode);
        mail = await _mails.Next();
        Assert.Equal("ann@example.com", mail.To); Assert.Contains("approved", mail.Subject);
        var ann = Browser();
        Assert.Equal(HttpStatusCode.OK, (await Post(ann, "login", new { userName = "ann", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ann.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ann.GetAsync("/api/sign-ups")).StatusCode);
        Assert.Equal((false, "ann@example.com"), People.List().Where(u => u.UserName == "ann").Select(u => (u.IsAdmin, u.SignedUpWith!)).Single());
        Assert.Contains("approved after signing up", await boss.GetStringAsync("/api/audit"));
    }

    [Fact]
    public async Task Someone_from_another_service_waits_as_well_and_can_be_declined()
    {
        Start(ServerModes.PrivateCatalogue, Approval);
        var http = Browser();
        Assert.Equal(Site + "/#/join", await Return(http, "google", await Away(http, "google")));
        Assert.True((await (await Post(http, "join", new { userName = "gina", about = "Gina" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("waiting").GetBoolean());
        Assert.Null(await Me(http));
        Assert.Equal(Site + "/#/signin/waiting", await Return(http, "google", await Away(http, "google")));
        Assert.Null(await Me(http));
        // There is no password, so not even that someone waits is told.
        foreach (var password in new[] { "", "decoy password" }) Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Browser(), "login", new { userName = "gina", password })).StatusCode);

        var boss = await Boss();
        Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsync($"/api/sign-ups/{People.Waiting().Single().Id}/decline", null)).StatusCode);
        Assert.Empty(People.Waiting());
        Assert.DoesNotContain("gina", await boss.GetStringAsync("/api/audit"));
        // Declined people can try again, and get in the same way once they are approved.
        Assert.Equal(Site + "/#/join", await Return(http, "google", await Away(http, "google")));
        await Post(http, "join", new { userName = "gina", about = "Gina again" });
        (await boss.PostAsync($"/api/sign-ups/{People.Waiting().Single().Id}/approve", null)).EnsureSuccessStatusCode();
        Assert.Equal(Site + "/#/browse", await Return(http, "google", await Away(http, "google")));
        Assert.Equal("gina", await Me(http));
    }

    [Fact]
    public void Only_so_many_can_wait_and_not_for_ever()
    {
        Start(settings: Approval);
        for (var i = 0; i < Accounts.MostWaiting; i++) Assert.Null(People.Join(People.Begin(new Pending("github", Subject: "s" + i)), "user" + i, null, "Someone").Account);
        var late = People.Begin(new Pending("github", Subject: "late"));
        Assert.Contains("Too many", Assert.Throws<DeviceRepoException>(() => People.Join(late, "late", null, "Late")).Message);
        // The sign-up is not used up by that.
        People.Decline(People.Waiting()[0].Id);
        People.Join(late, "late", null, "Late");

        People.Begin(new Pending(Pending.Mail, "never@example.com"));
        People.SignIn(People.List().Single(), "PC", isBrowser: true); People.SignedInFrom("boss", "203.0.113.9");
        long Rows(string table) { using var db = new SqliteConnection($"Data Source={_folder["server"]}/accounts.db"); db.Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT COUNT(*) FROM " + table; return (long)c.ExecuteScalar()!; }
        People.RemoveExpired(DateTimeOffset.UtcNow.AddHours(23));
        Assert.Equal((1, Accounts.MostWaiting, 1), (Rows("pending"), Rows("waiting"), Rows("sessions")));
        People.RemoveExpired(DateTimeOffset.UtcNow.AddHours(25));
        Assert.Equal((0, Accounts.MostWaiting, 1), (Rows("pending"), Rows("waiting"), Rows("sessions")));
        People.RemoveExpired(DateTimeOffset.UtcNow.AddDays(31));
        Assert.Equal((0, 0, 0, 1), (Rows("pending"), Rows("waiting"), Rows("sessions"), Rows("known_addresses")));
        People.RemoveExpired(DateTimeOffset.UtcNow.AddDays(181));
        Assert.Equal((0, 1), (Rows("known_addresses"), Rows("users")));
    }

    [Fact]
    public async Task A_forgotten_password_is_replaced_with_a_mailed_link()
    {
        Start(settings: Everything);
        People.Join(People.Begin(new Pending(Pending.Mail, "ann@example.com")), "ann", Password);
        var old = Browser();
        await Post(old, "login", new { userName = "ann", password = Password });
        Assert.Equal(HttpStatusCode.NoContent, (await Post(Browser(), "forgot", new { email = "nobody@example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(Browser(), "forgot", new { email = "ann@example.com" })).StatusCode);
        var mail = await _mails.Next();
        Assert.Equal("ann@example.com", mail.To);
        var token = Regex.Match(mail.Text, "/#/reset/([0-9a-f]{64})\n").Groups[1].Value;
        // A link for one purpose is no good for the other.
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "join", new { token, userName = "eve", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "reset", new { token = People.Begin(new Pending(Pending.Mail, "eve@example.com")), password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(Browser(), "reset", new { token, password = "another good password" })).StatusCode);
        Assert.Null(await Me(old));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Browser(), "login", new { userName = "ann", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(Browser(), "login", new { userName = "ann", password = "another good password" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "reset", new { token, password = "a third good password" })).StatusCode);

        // A block stays, whoever has the mail.
        var late = People.Begin(new Pending(Pending.Reset, User: "ann"));
        People.Change("ann", null, disabled: true, null);
        People.ResetPassword(late, "a third good password");
        Assert.Null(People.Check("ann", "a third good password"));
        await Post(Browser(), "forgot", new { email = "ann@example.com" });
        Assert.False(_mails.Sent.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Links_run_out()
    {
        Start(settings: Everything);
        void Age(int minutes)
        {
            using var db = new SqliteConnection($"Data Source={_folder["server"]}/accounts.db"); db.Open();
            using var c = db.CreateCommand(); c.CommandText = "UPDATE pending SET created_at = $t"; c.Parameters.AddWithValue("$t", DateTime.UtcNow.AddMinutes(-minutes).ToString("yyyy-MM-dd HH:mm:ss.fffK")); c.ExecuteNonQuery();
        }
        People.Add("ann", Password, false);
        var (mail, service, reset) = (People.Begin(new Pending(Pending.Mail, "bob@example.com")), People.Begin(new Pending("google", Subject: "7")), People.Begin(new Pending(Pending.Reset, User: "ann")));
        Age(61);
        Assert.Throws<DeviceRepoException>(() => People.ResetPassword(reset, Password));
        Assert.Throws<DeviceRepoException>(() => People.Join(service, "carl", null));
        Age(25 * 60);
        Assert.Throws<DeviceRepoException>(() => People.Join(mail, "bob", Password));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Someone_signs_up_and_in_with_another_service()
    {
        Start(settings: Everything);
        // The service says that this is the administrator's address, which must not matter.
        People.Join(People.Begin(new Pending(Pending.Mail, "boss@example.com")), "chief", Password); People.Change("chief", isAdmin: true, null, null);
        var http = Browser();
        var start = await http.GetAsync("/api/auth/with/google");
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?client_id=g-id&redirect_uri=" + Uri.EscapeDataString(Site + "/api/auth/with/google/return"), start.Headers.Location!.AbsoluteUri);
        var state = Regex.Match(start.Headers.Location.Query, "state=([0-9a-f]+)").Groups[1].Value;
        Assert.Equal(Site + "/#/join", await Return(http, "google", state));
        Assert.Null(await Me(http));
        Assert.Contains("client_secret=g-secret", _service.Asked[0].Body); Assert.Equal("Bearer secret-access", _service.Asked[1].Bearer);
        // Another browser has nothing to join with.
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "join", new { userName = "gina" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(http, "join", new { userName = "gina" })).StatusCode);
        Assert.Equal("gina", await Me(http));
        Assert.Equal("Google", People.List().Single(u => u.UserName == "gina").SignedUpWith);
        // There is no password, so none is right.
        foreach (var password in new[] { "", "decoy password", Password }) Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Browser(), "login", new { userName = "gina", password })).StatusCode);

        var again = Browser();
        Assert.Equal(Site + "/#/browse", await Return(again, "google", await Away(again, "google")));
        Assert.Equal("gina", await Me(again));
        // The same number at another service is another person.
        _service.User = """{"id":42,"login":"gina"}""";
        var other = Browser();
        Assert.Equal(Site + "/#/join", await Return(other, "github", await Away(other, "github")));

        _service.User = """{"sub":"42"}""";
        People.Change("gina", null, disabled: true, null);
        var blocked = Browser();
        Assert.Equal(Site + "/#/signin/blocked", await Return(blocked, "google", await Away(blocked, "google")));
        Assert.Null(await Me(blocked));

        // With sign-up turned off, those with an account still get in.
        People.Change("gina", null, disabled: false, null);
        Start(settings: [.. Everything.Where(s => s.Item1 != "SIGN_UP")]);
        var later = Browser();
        Assert.Equal(Site + "/#/browse", await Return(later, "google", await Away(later, "google")));
        _service.User = """{"sub":"43"}""";
        Assert.Equal(Site + "/#/signin/unknown", await Return(later, "google", await Away(later, "google")));
    }

    [Fact]
    public async Task Only_the_browser_that_left_can_come_back()
    {
        Start(settings: Everything);
        var (mine, theirs) = (Browser(), Browser());
        var state = await Away(theirs, "google");
        Assert.Equal(Site + "/#/signin/expired", await Return(mine, "google", state));
        await Away(mine, "google");
        Assert.Equal(Site + "/#/signin/expired", await Return(mine, "google", state));
        Assert.Equal(Site + "/#/signin/expired", await Return(theirs, "github", state));
        Assert.Empty(_service.Asked);
        var back = await Away(mine, "google");
        Assert.Equal(Site + "/#/signin/cancelled", (await mine.GetAsync("/api/auth/with/google/return?error=access_denied&state=" + back)).Headers.Location!.ToString());
        foreach (var bad in new[] { """{"error":"bad_verification_code"}""", "{}", "[]", "<html>" })
        {
            _service.Token = bad;
            Assert.Equal(Site + "/#/signin/failed", await Return(mine, "google", await Away(mine, "google")));
        }
        _service.Token = """{"access_token":"x"}"""; _service.User = """{"email":"a@example.com"}""";
        Assert.Equal(Site + "/#/signin/failed", await Return(mine, "google", await Away(mine, "google")));
    }

    [Fact]
    public async Task Nobody_takes_the_name_of_someone_who_was_here()
    {
        Start(ServerModes.Workspace, Everything);
        People.Add("ann", Password, false); People.Remove("ann");
        _server!.Services.GetRequiredService<Repository>().CreateProject(new ProjectChanges { Name = "Plant" }, new Viewer("olga", false));
        foreach (var name in new[] { "Ann", "olga" })
            Assert.Contains("is taken", await Error(await Post(Browser(), "join", new { token = People.Begin(new Pending(Pending.Mail, name + "@example.com")), userName = name, password = Password })));
        // An administrator still can.
        People.Add("ann", Password, false);
    }

    [Fact]
    public async Task Nobody_is_flooded_with_mails()
    {
        Start(settings: Everything);
        var http = Browser();
        foreach (var bad in new[] { "", "ann", "ann@localhost", "Ann <ann@example.com>", "ann@example.com\r\nBcc: bob@example.com", "ann@example.com,bob@example.com" }) Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, "signup", new { email = bad })).StatusCode);
        for (var i = 0; i < 6; i++) Assert.Equal(HttpStatusCode.NoContent, (await Post(http, "signup", new { email = "ann@example.com" })).StatusCode);
        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.NoContent, (await Post(http, "signup", new { email = $"bob{i}@example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(http, "signup", new { email = "carl@example.com" })).StatusCode);
        var to = new List<string>();
        while (to.LastOrDefault() != "bob3@example.com") to.Add((await _mails.Next()).To);
        Assert.Equal(3, to.Count(a => a == "ann@example.com"));
    }

    [Fact]
    public void Settings_that_cannot_work_stop_the_start()
    {
        static SignUpSettings Read(params (string Key, string Value)[] settings) => new(new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value)).Build());
        Assert.False(Read().Open); Assert.False(Read(("SIGN_UP", "")).Open);
        foreach (var settings in new (string, string)[][]
        {
            [("SIGN_UP", "yes")], [("SIGN_UP", "approval")], [("PRIVACY_URL", "privacy.html")], [("PRIVACY_URL", "javascript:alert(1)")], [("SIGN_UP", "on")], [("SIGN_UP", "on"), ("PUBLIC_URL", Site)], [("SMTP_HOST", "mail.example.com"), ("PUBLIC_URL", Site)],
            [("SMTP_HOST", "mail.example.com"), ("MAIL_FROM", "a@example.com"), ("PUBLIC_URL", "http://files.example.com")], [("GITHUB_CLIENT_ID", "a"), ("GITHUB_CLIENT_SECRET", "b")],
        }) Assert.Throws<DeviceRepoException>(() => Read(settings));
        Assert.Equal(Site, Read(Everything).PublicUrl);
        Assert.Contains("/contoso/", Read(("PUBLIC_URL", Site), ("MICROSOFT_CLIENT_ID", "a"), ("MICROSOFT_CLIENT_SECRET", "b"), ("MICROSOFT_TENANT", "contoso")).Providers.Single().Token);
    }
}
