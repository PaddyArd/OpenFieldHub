using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DeviceRepo.Server;

/// <summary>
/// Gives out the web page. Its scripts and styles are at an address with a checksum of all of them, which changes with each version. Services
/// such as Cloudflare tell browsers to keep files for hours, whatever this server says, and an old script does not fit a new server.
/// </summary>
internal static partial class Page
{
    public static void UsePage(this WebApplication app)
    {
        var files = app.Environment.WebRootFileProvider;
        var root = app.Environment.WebRootPath;
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            all.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root, file)));
            all.AppendData(File.ReadAllBytes(file));
        }
        var place = "v/" + Convert.ToHexStringLower(all.GetHashAndReset())[..16];
        var page = Encoding.UTF8.GetBytes(OwnFiles().Replace(File.ReadAllText(Path.Combine(root, "index.html")), "$1" + place + "/$2"));

        app.Use(async (http, next) =>
        {
            if (http.Request.Path.Value is not ("/" or "/index.html") || !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))) { await next(); return; }
            // Never kept, because it names the address of the other files.
            http.Response.Headers.CacheControl = "no-store";
            http.Response.ContentType = "text/html; charset=utf-8";
            http.Response.ContentLength = page.Length;
            if (HttpMethods.IsGet(http.Request.Method)) await http.Response.Body.WriteAsync(page, http.RequestAborted);
        });
        // The scripts load each other from beside themselves, so all of them come from the new address. The pictures in them are at the old one.
        foreach (var at in new[] { "/" + place, "" })
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files, RequestPath = at, OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });
    }

    [GeneratedRegex("""((?:src|href)=")(js/|fonts/|app\.css)""")] private static partial Regex OwnFiles();
}
