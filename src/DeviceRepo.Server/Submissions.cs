using System.Threading.RateLimiting;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using Microsoft.AspNetCore.Http.Features;

namespace DeviceRepo.Server;

public sealed record SubmissionAnswer(string? Answer);
public sealed record Stars(int? Value);

/// <summary>Keeps one person from keeping the server and its administrators busy with files.</summary>
public sealed class SubmissionLimits : IDisposable
{
    private readonly PartitionedRateLimiter<string> _perPerson = Hourly(30), _perNetwork = Hourly(60);
    /// <summary>Reading a file that was made to be slow must not take more than one processor.</summary>
    private readonly SemaphoreSlim _reading = new(1);

    private static PartitionedRateLimiter<string> Hourly(int most) => PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key,
        _ => new FixedWindowRateLimiterOptions { PermitLimit = most, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));

    public void Count(HttpContext http)
    {
        using var person = _perPerson.AttemptAcquire(http.User().UserName.ToLowerInvariant());
        using var network = _perNetwork.AttemptAcquire(Limits.Network(http.Connection.RemoteIpAddress));
        if (!person.IsAcquired || !network.IsAcquired) throw new Refused(429, "You have sent a lot in a short time. Try again in an hour.");
    }

    public async Task<IDisposable> BeginReading(CancellationToken stop)
    {
        if (!await _reading.WaitAsync(TimeSpan.FromSeconds(20), stop)) throw new Refused(503, "The server is busy with the files of others. Try again in a moment.");
        return new Turn(_reading);
    }

    private sealed class Turn(SemaphoreSlim reading) : IDisposable { public void Dispose() => reading.Release(); }
    public void Dispose() { _perPerson.Dispose(); _perNetwork.Dispose(); _reading.Dispose(); }
}

/// <summary>What people with an account give to a catalogue. Nothing of it is in the library before an administrator has approved it.</summary>
internal static class SubmissionEndpoints
{
    public static void MapSubmissions(this WebApplication app)
    {
        // The form has some text beside the file.
        const long most = Repository.MostInSubmission + 64 * 1024;
        var api = app.MapGroup("/api").DisableAntiforgery();

        api.MapGet("/submissions", (HttpContext http, Repository repo) => repo.GetSubmissions(http.Viewer())).OnlyInCatalogue(Level.User);
        api.MapPost("/submissions", async (HttpContext http, Repository repo, SubmissionLimits limits) =>
        {
            limits.Count(http);
            if (!http.Request.HasFormContentType) throw new DeviceRepoException("Send a file, or say what is missing.");
            var form = await http.Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = most, ValueCountLimit = 20 }, http.RequestAborted);
            if (form.Files.Count > 1) throw new DeviceRepoException("Send one file at a time.");
            string? Value(string key) => form[key].ToString() is { Length: > 0 } text ? text : null;
            if (form.Files.Count == 0) return repo.Submit(new NewSubmission(null, null, null, Value("note"), Value("url")), http.User().UserName);
            using var turn = await limits.BeginReading(http.RequestAborted);
            var file = (await ApiEndpoints.ReadFiles(form.Files))[0];
            return repo.Submit(new NewSubmission(file.Name, file.Data, Value("source"), Value("note"), Value("url")), http.User().UserName);
        }).OnlyInCatalogue(Level.User).WithMetadata(new Access.Accepts(most));
        api.MapDelete("/submissions/{id}", (string id, HttpContext http, Repository repo) => { repo.RemoveSubmission(id, http.Viewer()); return Results.NoContent(); }).OnlyInCatalogue(Level.User);

        api.MapGet("/submissions/{id}/file", (string id, HttpContext http, Repository repo) =>
        {
            var (name, sha) = repo.GetSubmittedFile(id, http.Viewer());
            // Only ever to be saved. The browser must not show or run anything of it on this page.
            return Results.File(repo.Blobs.Find(sha), "application/octet-stream", name);
        }).OnlyInCatalogue(Level.Administrator);
        api.MapPost("/submissions/{id}/approve", async (string id, SubmissionAnswer body, HttpContext http, Repository repo, SubmissionLimits limits) =>
        {
            using var turn = await limits.BeginReading(http.RequestAborted);
            return Results.Ok(new { result = repo.Approve(id, body.Answer, http.Viewer()) });
        }).OnlyInCatalogue(Level.Administrator);
        api.MapPost("/submissions/{id}/decline", (string id, SubmissionAnswer body, HttpContext http, Repository repo) => { repo.Decline(id, body.Answer, http.Viewer()); return Results.NoContent(); }).OnlyInCatalogue(Level.Administrator);

        api.MapPut("/revisions/{id}/rating", (string id, Stars body, HttpContext http, Repository repo) => { repo.Rate(id, body.Value, http.User().UserName); return Results.NoContent(); }).OnlyInCatalogue(Level.User);
    }
}
