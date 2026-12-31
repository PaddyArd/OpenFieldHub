using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Updates;
using DeviceRepo.Server;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
// It warns that the ports come from Https.Listen and not from the settings, which is on purpose.
builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Error);
var data = Path.GetFullPath(builder.Configuration["DATA_DIR"] ?? "data");
var maxUpload = (long.TryParse(builder.Configuration["MAX_UPLOAD_MB"], out var mb) ? mb : 512) * 1024 * 1024;
var isDemo = builder.Configuration["SERVER_MODE"]?.Trim().ToLowerInvariant() == ServerModes.Demo;
// Nobody signs up for a demo, and it needs nothing from GitHub.
if (isDemo) (builder.Configuration["SIGN_UP"], builder.Configuration["UPDATE_CHECK"]) = ("off", "off");
builder.Services.AddSingleton(_ => new Https(Path.Combine(data, "https"), builder.Configuration));
builder.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = maxUpload; k.Limits.MaxConcurrentConnections = 2000; k.AddServerHeader = false; k.ApplicationServices.GetRequiredService<Https>().Listen(k); });
builder.Services.Configure<FormOptions>(f => f.MultipartBodyLengthLimit = maxUpload);
builder.Services.AddSingleton(_ =>
{
    Directory.CreateDirectory(data);
    var opened = isDemo ? Demo.MakeLibrary(data) : new Repository(Path.Combine(data, "library"), isServer: true);
    opened.Blobs.KeepFree = (long.TryParse(builder.Configuration["MIN_FREE_MB"], out var least) ? least : 1024) * 1024 * 1024;
    return opened;
});
builder.Services.AddSingleton(_ => { Directory.CreateDirectory(data); return new Accounts(Path.Combine(data, "accounts.db")); });
builder.Services.AddSingleton<SignInLimiter>();
builder.Services.AddSingleton<Limits>();
builder.Services.AddSingleton<SignUpSettings>();
builder.Services.AddSingleton<SignUpLimits>();
builder.Services.AddSingleton<SubmissionLimits>();
builder.Services.AddSingleton<Catalogues>();
builder.Services.AddSingleton<IMailer, SmtpMailer>();
builder.Services.AddSingleton<MailQueue>();
builder.Services.AddHostedService(s => s.GetRequiredService<MailQueue>());
// The answers of the services are short, and none of them sends the server on to another address.
builder.Services.AddHttpClient<ProviderClient>(c => { c.Timeout = TimeSpan.FromSeconds(15); c.MaxResponseContentBufferSize = 1 << 20; })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddSingleton<AccountLog>();
builder.Services.AddSingleton(ReleaseKey.Own);
builder.Services.AddSingleton<Releases>();
builder.Services.AddSingleton<Updates>();
builder.Services.AddHostedService(s => s.GetRequiredService<Updates>());
if (isDemo) { builder.Services.AddSingleton<Demo>(); builder.Services.AddHostedService(s => s.GetRequiredService<Demo>()); }
if (Ready.Wanted) builder.Services.AddHostedService<Ready>();
builder.Services.AddResponseCompression();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

// For an administrator who forgot the password: "reset-password <name>" sets a new one, prints it and stops.
if (args is ["reset-password", var forgetful])
{
    if (!File.Exists(Path.Combine(data, "accounts.db"))) { Console.Error.WriteLine($"There are no users in {data}."); return 1; }
    var fresh = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(10));
    try { new Accounts(Path.Combine(data, "accounts.db")).Change(forgetful, null, disabled: false, fresh); }
    catch (DeviceRepoException ex) { Console.Error.WriteLine(ex.Message); return 1; }
    Console.WriteLine($"The new password for {forgetful} is {fresh}. Change it after signing in.");
    return 0;
}

// For an administrator who cannot get in over HTTPS.
if (args is ["allow-http"])
{
    Https.AllowHttp(Path.Combine(data, "https"));
    Console.WriteLine("HTTP is on again from the next start of the server.");
    return 0;
}

// For the container that makes the snapshots, and for restoring one.
if (SnapshotCommands.Run(args, builder.Configuration, data) is { } code) return code;

if (Snapshots.IsHalfRestored(data)) { Console.Error.WriteLine("A restore was interrupted, so there is no library. Run the restore again."); return 1; }
Directory.CreateDirectory(data);
using var running = Snapshots.HoldData(data);
if (running is null) Console.Error.WriteLine($"Another server or a restore is using {data}.");

Ready.Clear();
builder.Services.AddHostedService<Cleaner>();
var app = builder.Build();
var log = app.Logger;
var accounts = app.Services.GetRequiredService<Accounts>();
// Opens the library now, so that a damaged one stops the start and not the first visitor.
Repository library;
try { library = app.Services.GetRequiredService<Repository>(); library.StartAs(ServerModes.Read(builder.Configuration["SERVER_MODE"])); app.Services.GetRequiredService<SignUpSettings>(); app.Services.GetRequiredService<Catalogues>(); }
catch (DeviceRepoException ex) { log.LogCritical("{Reason}", ex.Message); return 1; }

// A demo has no accounts at all.
if (!accounts.Any && !isDemo)
{
    var (name, password) = (builder.Configuration["ADMIN_USERNAME"], builder.Configuration["ADMIN_PASSWORD"]);
    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(password))
    {
        log.LogCritical("There are no users yet. Set ADMIN_USERNAME and ADMIN_PASSWORD to create the first administrator, then start the server again.");
        return 1;
    }
    try { accounts.Add(name, password, isAdmin: true); app.Services.GetRequiredService<Https>().SetRedirect(true); }
    catch (DeviceRepoException ex) { log.LogCritical("The first administrator could not be created. {Reason}", ex.Message); return 1; }
    log.LogInformation("Created the first administrator, {Name}.", name);
}

app.UseResponseCompression();
try { if (Limits.Proxies(builder.Configuration["TRUSTED_PROXY"]) is { } proxies) app.UseForwardedHeaders(proxies); }
catch (DeviceRepoException ex) { log.LogCritical("{Reason}", ex.Message); return 1; }
app.UseSecurity();
app.UsePage();
app.MapApi();
app.MapSignUp();
app.MapSubmissions();
app.MapCatalogues();
app.MapSync();
app.MapHttps();
app.MapUpdates();
app.MapManagement();
app.MapVersions();
app.MapSnapshots(data);
if (isDemo) app.MapDemo();
app.MapFallback("/api/{**rest}", () => Results.Json(new { error = "There is nothing at this address." }, statusCode: 404)).InCatalogue(Level.Visitor).InDemo();
// The page finds its files beside itself, so UsePage only serves it at its own address. The way back is relative too, because a proxy can have the server under a path.
app.MapFallback("/{**rest:nonfile}", (string? rest) => Results.Redirect(string.Concat(Enumerable.Repeat("../", (rest ?? "").Count(c => c == '/'))) is { Length: > 0 } up ? up : "./"));
log.LogInformation("OpenFieldHub {Version}, a {Mode}, data in {Folder}", Security.Version, library.IsCatalogue && !library.IsOpenToAnyone ? "catalogue for people with an account" : library.Mode, data);
if (app.Services.GetRequiredService<SignUpSettings>() is { Open: true, PrivacyUrl: null }) log.LogWarning("People can sign up, but PRIVACY_URL is not set, so they are not told what happens to their data.");
var https = app.Services.GetRequiredService<Https>();
if (https.Problem is not null) log.LogError("HTTPS: {Problem}", https.Problem);
if (https.Status is { Certificate: { } certificate } status)
{
    log.LogInformation("HTTPS uses a {Kind} certificate, valid until {Until:yyyy-MM-dd}, with the SHA-256 fingerprint {Fingerprint}", status.OwnCertificate ? "loaded" : "self-signed", certificate.Until, certificate.Fingerprint);
    if (certificate.Until < DateTimeOffset.UtcNow.AddDays(30)) log.LogWarning("The HTTPS certificate expires on {Until:yyyy-MM-dd}. An administrator can replace it under Connection.", certificate.Until);
    if (status.HttpOff) log.LogInformation("HTTP is turned off.");
}
app.Run();
return 0;

/// <summary>Visible to the tests.</summary>
public partial class Program;
