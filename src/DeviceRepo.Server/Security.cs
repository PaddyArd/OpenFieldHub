using System.Reflection;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using Microsoft.AspNetCore.Http.Features;

namespace DeviceRepo.Server;

internal static class Security
{
    /// <summary>
    /// Browsers share cookies between the ports of a server, and do not let a page without HTTPS replace a secure one. With one name for both,
    /// signing in over HTTP would fail after signing in over HTTPS.
    /// </summary>
    public static string Cookie(HttpContext http) => IsSecure(http) ? "__Secure-devicerepo" : "devicerepo";
    /// <summary>Whether the browser uses HTTPS, to this server or to a proxy in front of it.</summary>
    /// <remarks>A catalogue and a demo believe only the proxies in TRUSTED_PROXY. A workspace has always believed anyone, and only the sender itself is misled.</remarks>
    public static bool IsSecure(HttpContext http) => http.Request.IsHttps || http.Request.Headers["X-Forwarded-Proto"] == "https" && http.RequestServices.GetRequiredService<Repository>() is { IsCatalogue: false, IsDemo: false };
    /// <summary>Whether a password could be read on the way. On the same computer it cannot.</summary>
    public static bool IsExposed(HttpContext http) => !IsSecure(http) && http.Connection.RemoteIpAddress is { } from && !System.Net.IPAddress.IsLoopback(from);
    /// <summary>Browsers do not let other sites send this header, so it proves that a change comes from our own page.</summary>
    public const string PageHeader = "X-DeviceRepo";
    /// <summary>More than any sign-in needs. Someone without an account must not be able to fill the memory.</summary>
    public const int MostBeforeSignIn = 16 * 1024;
    public static readonly string Version = typeof(Security).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    /// <summary>What a visitor may send, which is enough for a long list of devices to export.</summary>
    public const int MostFromVisitors = 256 * 1024;

    public static Account User(this HttpContext http) => (Account)http.Items["user"]!;
    public static Account? UserOrNull(this HttpContext http) => http.Items["user"] as Account;
    public static Viewer Viewer(this HttpContext http) => new(http.User().UserName, http.User().IsAdmin);
    public static string? Token(this HttpContext http) => http.Items["token"] as string;

    public static void UseSecurity(this WebApplication app) => app.Use(async (http, next) =>
    {
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        // Linked pictures may be on any server.
        headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; connect-src 'self'; img-src 'self' data: blob: http: https:; frame-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

        if (!http.Request.Path.StartsWithSegments("/api"))
        {
            // Not kept by the browser, so that an administrator can take it back. The apps use other addresses and are not affected.
            if (!IsSecure(http) && app.Services.GetRequiredService<Https>().RedirectPort is { } port && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)))
            {
                headers.CacheControl = "no-store";
                http.Response.Redirect($"https://{new HostString(http.Request.Host.Host, port)}{http.Request.PathBase}{http.Request.Path}{http.Request.QueryString}", permanent: false, preserveMethod: true);
                return;
            }
            await next(); return;
        }
        headers.CacheControl = "no-store";
        try
        {
            if (app.Services.GetService<Demo>() is { } demo) { await InDemo(http, demo, next); return; }
            var bearer = http.Request.Headers.Authorization.ToString() is var a && a.StartsWith("Bearer ", StringComparison.Ordinal) ? a[7..] : null;
            var token = bearer ?? http.Request.Cookies[Cookie(http)];
            if (token is { Length: 64 } && http.RequestServices.GetRequiredService<Accounts>().Resolve(token, out var computer) is { } user)
                (http.Items["user"], http.Items["token"], Repository.Via) = (user, token, computer);
            http.RequestServices.GetRequiredService<Limits>().CountRequest(http);
            Repository.Batch = http.Request.Headers[Repository.BatchHeader];

            // Without an address that exists, someone has to be signed in to be told so.
            var library = http.RequestServices.GetRequiredService<Repository>();
            if (Access.Of(http.GetEndpoint(), library.IsCatalogue) is not { } level) throw new Refused(403, library.IsCatalogue ? "This server is a catalogue. It has no projects, and the apps cannot connect to it." : "Only a catalogue has this, and this server is a workspace.");
            var signedIn = http.UserOrNull() is not null;
            // An app whose sign-in has ended has to hear that, and not get a visitor's answer.
            var visits = level == Level.Visitor && !signedIn && bearer is null && library.IsOpenToAnyone;
            // Anyone can have an account in a catalogue, so it does not let them send more either.
            if (!signedIn || http.IsVisitor() || http.Request.Path.StartsWithSegments("/api/auth"))
            {
                var limit = signedIn && http.GetEndpoint()?.Metadata.GetMetadata<Access.Accepts>() is { } more ? more.Bytes : visits || signedIn && level == Level.Visitor ? MostFromVisitors : MostBeforeSignIn;
                if (http.Request.ContentLength > limit) throw new Refused(413, "The request is too large.");
                if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = limit;
            }
            // Tells a page that still believes someone is signed in.
            if (visits) headers["X-DeviceRepo-Visitor"] = "1";
            if (!signedIn && level != Level.Anyone && !visits) { http.Response.StatusCode = 401; return; }
            if (bearer is null && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && http.GetEndpoint()?.Metadata.GetMetadata<ForApps>() is null && !http.Request.Headers.ContainsKey(PageHeader))
                throw new Refused(400, "This request did not come from the web page.");
            if (level == Level.Administrator && !http.User().IsAdmin) throw new Refused(403, "Only an administrator can do this.");
            await next();
        }
        catch (Exception ex) when (!http.Response.HasStarted && Describe(ex) is var (status, message) && status != 0)
        {
            http.Response.StatusCode = status;
            await http.Response.WriteAsJsonAsync(new { error = message });
        }
    });

    /// <summary>A demo has no accounts. Only what is marked for it is open, and changes go to a copy that belongs to the visitor.</summary>
    private static async Task InDemo(HttpContext http, Demo demo, Func<Task> next)
    {
        http.RequestServices.GetRequiredService<Limits>().CountRequest(http);
        if (Access.ChangesDemo(http) is not { } changes) throw new Refused(403, "This is only a demo. It takes no files and has no accounts, and the apps cannot connect to it. Run your own server to use this.");
        if (http.Request.ContentLength > Demo.MostInRequest) throw new Refused(413, "This is too large for the demo.");
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = Demo.MostInRequest;
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !http.Request.Headers.ContainsKey(PageHeader))
            throw new Refused(400, "This request did not come from the web page.");
        (http.Items["user"], Repository.Via) = (Demo.Someone, "Demo");
        demo.Begin(http, changes);
        await next();
    }

    private static (int Status, string Message) Describe(Exception ex) => ex switch
    {
        Refused r => (r.Status, r.Message),
        TooManyTriesException => (429, ex.Message),
        NotFoundException => (404, ex.Message),
        DeviceRepoException => (400, ex.Message),
        BadHttpRequestException { StatusCode: 413 } => (413, "The upload is too large for this server."),
        BadHttpRequestException b => (b.StatusCode, "The request could not be read."),
        InvalidDataException => (400, "The upload could not be read. It may be too large."),
        _ => (0, ""),
    };
}

/// <summary>Marks an address that apps use before they have a sign-in, so that it cannot ask for the header of the page.</summary>
internal sealed class ForApps;

internal sealed class Refused(int status, string message) : Exception(message)
{
    public int Status => status;
}
