using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DeviceRepo.Tests;

/// <summary>A proxy can have the server under a path, such as example.com/repo. The page then must not ask for anything outside of it.</summary>
public sealed partial class PagePathTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _server;

    public PagePathTests() => _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("DATA_DIR", _folder["server"]); b.UseSetting("ADMIN_USERNAME", "boss"); b.UseSetting("ADMIN_PASSWORD", "correct horse battery");
    });

    public void Dispose() { _server.Dispose(); _folder.Dispose(); }

    [Theory, InlineData("/projects", "./"), InlineData("/projects/", "../"), InlineData("/a/b/c", "../../")]
    public async Task Any_other_address_leads_back_to_the_page(string address, string back)
    {
        var http = _server.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var answer = await http.GetAsync(address);
        Assert.Equal((HttpStatusCode.Redirect, back), (answer.StatusCode, answer.Headers.Location!.OriginalString));
        Assert.Equal("/", new Uri(new Uri("https://localhost" + address), back).AbsolutePath);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/missing.js")).StatusCode);
    }

    [Fact]
    public async Task The_page_has_no_address_that_starts_at_the_root()
    {
        var http = _server.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var page = await http.GetStringAsync("/");
        var scripts = new Queue<string>(["js/main.js", "js/theme.js"]);
        var seen = new HashSet<string>(scripts);
        foreach (var text in new[] { page, await http.GetStringAsync("app.css"), await http.GetStringAsync("fonts/fonts.css") }) Assert.DoesNotMatch(FromRoot(), text);
        while (scripts.TryDequeue(out var script))
        {
            var text = await http.GetStringAsync(script);
            Assert.False(FromRoot().IsMatch(text), script + ": " + FromRoot().Match(text).Value);
            foreach (Match import in Imports().Matches(text)) if (seen.Add("js/" + import.Groups[1].Value)) scripts.Enqueue("js/" + import.Groups[1].Value);
        }
        Assert.True(seen.Count > 10);
    }

    [Fact]
    public async Task Scripts_and_styles_have_an_address_of_their_own_for_each_version()
    {
        var http = _server.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var answer = await http.GetAsync("/");
        Assert.Equal(("text/html", true), (answer.Content.Headers.ContentType!.MediaType, answer.Headers.CacheControl!.NoStore));
        var page = await answer.Content.ReadAsStringAsync();
        var place = Regex.Match(page, "src=\"(v/[0-9a-f]{16}/)js/main\\.js\"").Groups[1].Value;
        Assert.NotEmpty(place);
        // A script or style without it could be an old one that a browser or a service in between has kept.
        Assert.DoesNotMatch("(src|href)=\"(js|fonts|app)", page);
        foreach (var file in new[] { "js/main.js", "js/theme.js", "js/signin.js", "app.css", "fonts/fonts.css", "fonts/inter-latin.woff2" })
            Assert.Equal(await http.GetByteArrayAsync(file), await http.GetByteArrayAsync(place + file));
        Assert.Equal(page, await http.GetStringAsync("/index.html"));
        using var head = new HttpRequestMessage(HttpMethod.Head, "/");
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(head)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("v/0000000000000000/js/main.js")).StatusCode);
    }

    [GeneratedRegex("""["'`(]/(api|js|img|fonts|icon|app\.css)\b[^"'`]*|(src|href)["']?[:=] ?["'`]/[^"'`]*""")] private static partial Regex FromRoot();
    [GeneratedRegex("""from '\./([\w.]+)'""")] private static partial Regex Imports();
}
