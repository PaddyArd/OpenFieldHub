using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

public sealed record MailAddressBody(string? Email);
public sealed record NewOwnAccount(string? Token, string? UserName, string? Password, string? About = null);
public sealed record NewOwnPassword(string? Token, string? Password);

/// <summary>What the administrator of the container has set up for people who make their own accounts. Everything is off without settings.</summary>
public sealed class SignUpSettings
{
    /// <summary>Whether people can make accounts. Those who have one can sign in with it either way.</summary>
    public bool Open { get; }
    /// <summary>Whether an administrator has to approve each account before anyone can sign in with it.</summary>
    public bool NeedsApproval { get; }
    /// <summary>What whoever runs the server tells people about their data. Null if there is nothing.</summary>
    public string? PrivacyUrl { get; }
    /// <summary>Where people reach the server, without a slash at the end. Never taken from a request, because a sender can put any name there.</summary>
    public string PublicUrl { get; }
    public bool SendsMail { get; }
    public string SmtpHost { get; }
    public int SmtpPort { get; }
    public string? SmtpUser { get; }
    public string? SmtpPassword { get; }
    public string MailFrom { get; }
    public IReadOnlyList<Provider> Providers { get; }

    public SignUpSettings(IConfiguration settings)
    {
        string? Text(string key) => settings[key]?.Trim() is { Length: > 0 } text ? text : null;
        (Open, NeedsApproval) = Text("SIGN_UP")?.ToLowerInvariant() switch
        {
            null or "off" => (false, false),
            "on" => (true, false),
            "approval" => (true, true),
            var other => throw new DeviceRepoException($"SIGN_UP is \"{other}\". It can be \"approval\", \"on\" or \"off\"."),
        };
        PrivacyUrl = Text("PRIVACY_URL");
        if (PrivacyUrl is not null && !(Uri.TryCreate(PrivacyUrl, UriKind.Absolute, out var notice) && notice.Scheme is "https" or "http")) throw new DeviceRepoException("PRIVACY_URL has to be the whole address of a web page, such as https://example.com/privacy.");
        PublicUrl = Text("PUBLIC_URL")?.TrimEnd('/') ?? "";
        SmtpHost = Text("SMTP_HOST") ?? "";
        SendsMail = SmtpHost.Length > 0;
        SmtpPort = Text("SMTP_PORT") is not { } port ? 587 : int.TryParse(port, out var n) && n is > 0 and < 65536 ? n : throw new DeviceRepoException("SMTP_PORT is not a port.");
        (SmtpUser, SmtpPassword, MailFrom) = (Text("SMTP_USERNAME"), settings["SMTP_PASSWORD"], Text("MAIL_FROM") ?? "");
        Providers = [.. Provider.All(Text)];
        if ((Open || SendsMail || Providers.Count > 0) && !(Uri.TryCreate(PublicUrl, UriKind.Absolute, out var url) && (url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback) && url.Query.Length == 0 && url.Fragment.Length == 0 && url.UserInfo.Length == 0))
            throw new DeviceRepoException("Signing up, mails and signing in with another service need PUBLIC_URL, the https address of this server, such as https://files.example.com.");
        if (SendsMail && !MailAddress.TryCreate(MailFrom, out _)) throw new DeviceRepoException("SMTP_HOST is set, so MAIL_FROM has to be the address that mails come from.");
        if (Open && !SendsMail && Providers.Count == 0) throw new DeviceRepoException("SIGN_UP is set, but there is no way to sign up. Set SMTP_HOST, or the ID and secret of Google, Microsoft or GitHub.");
    }
}

public interface IMailer { Task Send(string to, string subject, string text, CancellationToken stop); }

internal sealed class SmtpMailer(SignUpSettings settings) : IMailer
{
    public async Task Send(string to, string subject, string text, CancellationToken stop)
    {
        // Always encrypted, so that neither the password nor the links can be read on the way.
        using var smtp = new SmtpClient(settings.SmtpHost, settings.SmtpPort) { EnableSsl = true };
        if (settings.SmtpUser is not null) smtp.Credentials = new NetworkCredential(settings.SmtpUser, settings.SmtpPassword);
        using var mail = new MailMessage(new MailAddress(settings.MailFrom), new MailAddress(to)) { Subject = subject, Body = text, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        mail.Headers.Add("Auto-Submitted", "auto-generated");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        await smtp.SendMailAsync(mail, limit.Token);
    }
}

/// <summary>
/// Sends mails after the request that asked for them has been answered, so that the time of the answer does not tell whether an address has an account.
/// </summary>
public sealed class MailQueue(IMailer mailer, ILogger<MailQueue> log) : BackgroundService
{
    private readonly Channel<(string To, string Subject, string Text)> _waiting = Channel.CreateBounded<(string, string, string)>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Add(string to, string subject, string text) => _waiting.Writer.TryWrite((to, subject, text));

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var (to, subject, text) in _waiting.Reader.ReadAllAsync(stop))
        {
            // Neither the address nor the server's answer, which can repeat it, belongs in the log.
            try { await mailer.Send(to, subject, text, stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError("A mail could not be sent: {Kind}{Status}. Check the SMTP settings.", ex.GetType().Name, ex is SmtpException smtp ? " " + smtp.StatusCode : ""); }
        }
    }
}

/// <summary>Keeps strangers from making accounts without end, and from using the server to flood someone with mails.</summary>
public sealed class SignUpLimits : IDisposable
{
    private readonly PartitionedRateLimiter<string> _mailsFrom = Hourly(10), _mailsTo = Hourly(3), _mails = Hourly(200), _accounts = Hourly(30), _returns = Hourly(100);

    private static PartitionedRateLimiter<string> Hourly(int most) => PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key,
        _ => new FixedWindowRateLimiterOptions { PermitLimit = most, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));

    private static bool Allows(PartitionedRateLimiter<string> limiter, string key) { using var lease = limiter.AttemptAcquire(key); return lease.IsAcquired; }
    private static void Require(PartitionedRateLimiter<string> limiter, HttpContext http)
    {
        if (!Allows(limiter, Limits.Network(http.Connection.RemoteIpAddress))) throw new Refused(429, "Too many tries from your address. Try again in an hour.");
    }

    public void CountMailRequest(HttpContext http) => Require(_mailsFrom, http);
    /// <summary>Not told to the person who asks, because it says something about the address.</summary>
    public bool MayMail(string email) => Allows(_mailsTo, email.ToLowerInvariant()) && Allows(_mails, "");
    public void CountAccount(HttpContext http) => Require(_accounts, http);
    public void CountReturn(HttpContext http) => Require(_returns, http);

    public void Dispose() { foreach (var limiter in new[] { _mailsFrom, _mailsTo, _mails, _accounts, _returns }) limiter.Dispose(); }
}

internal static class SignUpEndpoints
{
    /// <summary>Holds what is needed when someone comes back from another service, for a few minutes.</summary>
    private const string AwayCookie = "devicerepo-away", JoinCookie = "devicerepo-join";

    public static void MapSignUp(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth").DisableAntiforgery().ForAnyone();

        auth.MapGet("/options", (HttpContext http, SignUpSettings settings, Accounts accounts) => new
        {
            signUp = settings.Open, approval = settings.NeedsApproval, privacy = settings.PrivacyUrl, mail = settings.SendsMail, providers = settings.Providers.Select(p => new { p.Id, p.Name }),
            hasPassword = http.UserOrNull() is { } user && accounts.HasPassword(user.UserName),
        });

        // ------------------------------------------------------------ by mail
        auth.MapPost("/signup", (MailAddressBody body, HttpContext http, SignUpSettings settings, Accounts accounts, SignUpLimits limits, MailQueue mails) =>
        {
            if (!settings.Open || !settings.SendsMail) throw new Refused(404, "This server does not let people sign up by email.");
            var email = Email(body.Email);
            limits.CountMailRequest(http);
            if (!limits.MayMail(email)) return Results.NoContent();
            // The answer is the same for an address with an account. Only its owner is told.
            if (accounts.WithEmail(email) is { } known)
                mails.Add(email, "You already have an account", $"Someone, probably you, wanted to sign up at {settings.PublicUrl} with this address.\n\nYou already have an account there. Your user name is {known.UserName}. If you forgot your password, choose \"Forgot password\" on the sign-in page.\n\nIf it was not you, you can ignore this mail.\n");
            else if (accounts.WaitsWithEmail(email))
                mails.Add(email, "Your account waits for approval", $"Someone, probably you, wanted to sign up at {settings.PublicUrl} with this address.\n\nYou already did. An administrator has to approve your account before you can sign in.\n\nIf it was not you, you can ignore this mail.\n");
            else
                mails.Add(email, "Confirm your address", $"Someone, probably you, wanted to sign up at {settings.PublicUrl} with this address.\n\nOpen this link to choose a user name and a password. It works once, for 24 hours:\n\n{settings.PublicUrl}/#/join/{accounts.Begin(new Pending(Pending.Mail, Email: email))}\n\nIf it was not you, you can ignore this mail. No account is made then.\n");
            return Results.NoContent();
        });

        auth.MapPost("/forgot", (MailAddressBody body, HttpContext http, SignUpSettings settings, Accounts accounts, SignUpLimits limits, MailQueue mails) =>
        {
            if (!settings.SendsMail) throw new Refused(404, "This server cannot send mails. Ask an administrator for a new password.");
            var email = Email(body.Email);
            limits.CountMailRequest(http);
            if (accounts.WithEmail(email) is { Disabled: false } known && limits.MayMail(email))
                mails.Add(email, "Choose a new password", $"Someone, probably you, asked for a new password at {settings.PublicUrl}. Your user name is {known.UserName}.\n\nOpen this link to choose one. It works once, for an hour:\n\n{settings.PublicUrl}/#/reset/{accounts.Begin(new Pending(Pending.Reset, User: known.UserName))}\n\nIf it was not you, you can ignore this mail. Your password stays as it is.\n");
            return Results.NoContent();
        });

        auth.MapPost("/reset", (NewOwnPassword body, HttpContext http, Accounts accounts, SignUpLimits limits, AccountLog log) =>
        {
            ApiEndpoints.RequireEncryption(http);
            limits.CountAccount(http);
            using var turn = http.RequestServices.GetRequiredService<Limits>().BeginPassword(known: false);
            log.Reset(http, accounts.ResetPassword(body.Token ?? "", body.Password));
            return Results.NoContent();
        });

        // ------------------------------------------------------------ the last step, for both ways
        auth.MapPost("/join", (NewOwnAccount body, HttpContext http, SignUpSettings settings, Accounts accounts, SignUpLimits limits, AccountLog log, Repository repo) =>
        {
            if (!settings.Open) throw new Refused(404, "This server does not let people sign up.");
            ApiEndpoints.RequireEncryption(http);
            var token = body.Token is { Length: > 0 } mailed ? mailed : http.Request.Cookies[JoinCookie] ?? "";
            var name = Name(body.UserName);
            // Projects and the history know people by name, so nobody may take one that someone else had.
            if (repo.CountProjectsOf(name) > 0) throw new DeviceRepoException($"The name {name} is taken. Choose another one.");
            limits.CountAccount(http);
            var about = settings.NeedsApproval ? About(body.About) : null;
            using var turn = http.RequestServices.GetRequiredService<Limits>().BeginPassword(known: false);
            var (account, how) = accounts.Join(token, name, body.Password, about);
            if (account is null)
            {
                http.Response.Cookies.Delete(JoinCookie, Options(settings, SameSiteMode.Strict, null));
                log.Waits(http, Provider.NameOf(how));
                return Results.Ok(new { waiting = true });
            }
            repo.ForgetWhoDeleted(name);
            repo.ForgetSubmitter(name);
            http.Response.Cookies.Delete(JoinCookie, Options(settings, SameSiteMode.Strict, null));
            log.SignedUp(http, account.UserName, Provider.NameOf(how));
            ApiEndpoints.StartSession(http, accounts, account);
            return Results.Ok(new { account.UserName, account.IsAdmin });
        });

        // ------------------------------------------------------------ another service
        // Both are opened as pages and not called by a script, so they lead somewhere even if something goes wrong.
        auth.MapGet("/with/{id}", (string id, HttpContext http, SignUpSettings settings) =>
        {
            if (settings.Providers.FirstOrDefault(p => p.Id == id) is not { } provider) throw new NotFoundException("This server does not offer that way to sign in.");
            ApiEndpoints.RequireEncryption(http);
            var (state, verifier) = (Random(), Random());
            http.Response.Cookies.Append(AwayCookie, $"{id}.{state}.{verifier}", Options(settings, SameSiteMode.Lax, TimeSpan.FromMinutes(10)));
            return Results.Redirect(provider.StartUrl(Return(settings, id), state, verifier));
        });

        auth.MapGet("/with/{id}/return", async (string id, string? code, string? state, HttpContext http, SignUpSettings settings, Accounts accounts, SignUpLimits limits, ProviderClient client, AccountLog log, ILogger<ProviderClient> problems) =>
        {
            IResult Back(string to) => Results.Redirect($"{settings.PublicUrl}/#/{to}");
            var away = (http.Request.Cookies[AwayCookie] ?? "").Split('.');
            http.Response.Cookies.Delete(AwayCookie, Options(settings, SameSiteMode.Lax, null));
            if (settings.Providers.FirstOrDefault(p => p.Id == id) is not { } provider) throw new NotFoundException("This server does not offer that way to sign in.");
            // Only the browser that left may come back, or someone could sign another person in to the wrong account.
            if (away.Length != 3 || away[0] != id || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(away[1]), Encoding.UTF8.GetBytes(state ?? ""))) return Back("signin/expired");
            if (string.IsNullOrEmpty(code)) return Back("signin/cancelled");
            limits.CountReturn(http);
            string subject;
            try { subject = await client.WhoIs(provider, code, Return(settings, id), away[2], http.RequestAborted); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidDataException)
            {
                problems.LogError("Signing in with {Provider} failed: {Reason}", provider.Name, ex.Message);
                return Back("signin/failed");
            }
            if (accounts.WithIdentity(id, subject) is { } account)
            {
                if (account.Disabled) { log.Refused(http, account.UserName); return Back("signin/blocked"); }
                log.SignedIn(http, account.UserName, "Web browser, with " + provider.Name);
                ApiEndpoints.StartSession(http, accounts, account);
                return Back("browse");
            }
            if (accounts.WaitsWithIdentity(id, subject)) return Back("signin/waiting");
            if (!settings.Open) return Back("signin/unknown");
            http.Response.Cookies.Append(JoinCookie, accounts.Begin(new Pending(id, Subject: subject)), Options(settings, SameSiteMode.Strict, Pending.ExternalLifetime));
            return Back("join");
        });

        // ------------------------------------------------------------ approval
        // By ID and not by name, because someone else can have taken the name since the list was shown.
        var waiting = app.MapGroup("/api/sign-ups").DisableAntiforgery().ForAdministrators();
        waiting.MapGet("", (Accounts accounts) => accounts.Waiting());
        waiting.MapPost("/{id}/approve", (string id, HttpContext http, SignUpSettings settings, Accounts accounts, AccountLog log, MailQueue mails, Repository repo) =>
        {
            var (name, email) = accounts.Approve(id, name => { repo.ForgetWhoDeleted(name); repo.ForgetSubmitter(name); });
            log.Approved(http, name);
            if (email is not null && settings.SendsMail)
                mails.Add(email, "Your account was approved", $"You can now sign in at {settings.PublicUrl} with the password that you chose. Your user name is {name}.\n");
            return Results.NoContent();
        });
        waiting.MapPost("/{id}/decline", (string id, HttpContext http, Accounts accounts, AccountLog log) =>
        {
            accounts.Decline(id);
            log.Declined(http);
            return Results.NoContent();
        });
    }

    private static string Return(SignUpSettings settings, string id) => $"{settings.PublicUrl}/api/auth/with/{id}/return";
    private static string Random() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private static CookieOptions Options(SignUpSettings settings, SameSiteMode mode, TimeSpan? age) => new() { HttpOnly = true, SameSite = mode, Secure = settings.PublicUrl.StartsWith("https:"), Path = "/", MaxAge = age };

    private static string Email(string? text)
    {
        var email = text?.Trim() ?? "";
        // Only the plain form, without a display name or anything that could add a line to the mail.
        if (email.Length > 254 || email.Any(c => c is <= ' ' or > '~' or '<' or '>' or '"' or ',' or ';') || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || !parsed.Host.Contains('.'))
            throw new DeviceRepoException("Enter an email address, such as name@example.com.");
        return email;
    }

    /// <summary>One line without invisible characters, so that it cannot pretend to be a part of the page.</summary>
    private static string About(string? text)
    {
        var about = new string([.. (text ?? "").Select(c => char.IsControl(c) ? ' ' : c).Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)]).Trim();
        if (about.Length is < 2 or > 200) throw new DeviceRepoException("Say in up to 200 characters who you are, so that an administrator can recognise you.");
        return about;
    }

    private static readonly string[] Reserved = ["admin", "administrator", "root", "server", "system", "support", "moderator", "catalogue", "visitor", "anonymous", "thelooneylab"];

    /// <summary>Stricter than for names that an administrator gives, so that nobody can look like someone else.</summary>
    private static string Name(string? text)
    {
        var name = text?.Trim() ?? "";
        if (name.Length is < 3 or > 40 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') || !char.IsAsciiLetterOrDigit(name[0]))
            throw new DeviceRepoException("A user name has 3 to 40 letters from A to Z, digits, dots, hyphens or underscores, and starts with a letter or digit.");
        if (Reserved.Contains(name.ToLowerInvariant())) throw new DeviceRepoException($"The name {name} is taken. Choose another one.");
        return name;
    }
}
