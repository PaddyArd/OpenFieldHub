using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace DeviceRepo.Server;

/// <summary>
/// A service whose accounts can be used to sign in. Only the number of the account there is asked for and kept. An email address from a
/// service must never be used to find an account here, because some of them pass on addresses that nobody has checked.
/// </summary>
public sealed record Provider(string Id, string Name, string ClientId, string Secret, string Authorize, string Token, string User, string Subject, string? Scope)
{
    public static IEnumerable<Provider> All(Func<string, string?> setting)
    {
        if (setting("GOOGLE_CLIENT_ID") is { } google && setting("GOOGLE_CLIENT_SECRET") is { } googleSecret)
            yield return new("google", "Google", google, googleSecret, "https://accounts.google.com/o/oauth2/v2/auth", "https://oauth2.googleapis.com/token", "https://openidconnect.googleapis.com/v1/userinfo", "sub", "openid");
        if (setting("MICROSOFT_CLIENT_ID") is { } microsoft && setting("MICROSOFT_CLIENT_SECRET") is { } microsoftSecret)
        {
            var login = "https://login.microsoftonline.com/" + Uri.EscapeDataString(setting("MICROSOFT_TENANT") ?? "common") + "/oauth2/v2.0/";
            yield return new("microsoft", "Microsoft", microsoft, microsoftSecret, login + "authorize", login + "token", "https://graph.microsoft.com/oidc/userinfo", "sub", "openid");
        }
        if (setting("GITHUB_CLIENT_ID") is { } github && setting("GITHUB_CLIENT_SECRET") is { } githubSecret)
            yield return new("github", "GitHub", github, githubSecret, "https://github.com/login/oauth/authorize", "https://github.com/login/oauth/access_token", "https://api.github.com/user", "id", null);
    }

    public static string NameOf(string id) => id switch { "google" => "Google", "microsoft" => "Microsoft", "github" => "GitHub", _ => "email" };

    public string StartUrl(string back, string state, string verifier)
    {
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = ClientId, ["redirect_uri"] = back, ["response_type"] = "code", ["state"] = state,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256",
        };
        if (Scope is not null) query["scope"] = Scope;
        return QueryHelpers.AddQueryString(Authorize, query);
    }
}

/// <summary>Asks a service who has just signed in there. The addresses are fixed, so nobody can send the server elsewhere.</summary>
public sealed class ProviderClient(HttpClient http)
{
    public async Task<string> WhoIs(Provider provider, string code, string back, string verifier, CancellationToken stop)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Post, provider.Token)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = back, ["client_id"] = provider.ClientId, ["client_secret"] = provider.Secret, ["code_verifier"] = verifier,
            }),
        };
        var token = Text(await Answer(ask, stop), "access_token") ?? throw new InvalidDataException("The service gave no access.");
        using var who = new HttpRequestMessage(HttpMethod.Get, provider.User);
        who.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Text(await Answer(who, stop), provider.Subject) ?? throw new InvalidDataException("The service did not say who signed in.");
    }

    private async Task<JsonElement> Answer(HttpRequestMessage request, CancellationToken stop)
    {
        request.Headers.Accept.Add(new("application/json"));
        request.Headers.UserAgent.Add(new("OpenFieldHub", null));
        using var response = await http.SendAsync(request, stop);
        var answer = await response.Content.ReadAsStringAsync(stop);
        // GitHub answers with 200 and an error in it. Only the short code of an error goes to the log, never the answer.
        using var json = response.IsSuccessStatusCode || answer.StartsWith('{') ? JsonDocument.Parse(answer) : null;
        if (!response.IsSuccessStatusCode || Text(json!.RootElement, "error") is not null)
        {
            var error = json is null ? null : Text(json.RootElement, "error");
            throw new InvalidDataException($"{request.RequestUri!.Host} answered {(int)response.StatusCode} {new string([.. (error ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(60)])}");
        }
        return json.RootElement.Clone();
    }

    private static string? Text(JsonElement from, string name) => from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(name, out var value) ? null : value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : null,
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };
}
