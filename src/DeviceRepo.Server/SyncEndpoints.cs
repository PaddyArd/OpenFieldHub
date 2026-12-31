using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;

namespace DeviceRepo.Server;

/// <summary>What the Windows and Linux apps use. The other side is <see cref="SyncClient"/>.</summary>
internal static class SyncEndpoints
{
    public static void MapSync(this WebApplication app)
    {
        var run = app.Services.GetRequiredService<Repository>().StartRun();
        app.MapGet("/api/info", (string? lastRun, HttpContext http, Repository repo) =>
            new ServerInfo("OpenFieldHub", repo.IsCatalogue && http.IsVisitor() ? "" : Security.Version, repo.LibraryId, http.UserOrNull()?.UserName, http.UserOrNull()?.IsAdmin ?? false,
                run, lastRun is null || repo.GetSetting("run:" + lastRun) is not null, SyncClient.Protocol, http.RequestServices.GetRequiredService<Updates>().MinimumProtocol, http.RequestServices.GetRequiredService<Https>().Port, repo.IsOpenToAnyone,
                !repo.IsCatalogue && http.UserOrNull() is { } user ? repo.OwnSettings(user.UserName) : null, http.UserOrNull()?.IsAdmin != true ? 0 : repo.IsCatalogue ? repo.CountWaitingSubmissions() : repo.CountOpenRequests(), repo.Mode,
                http.UserOrNull()?.IsAdmin == true ? http.RequestServices.GetRequiredService<Accounts>().CountWaiting() : 0)).ForAnyone().InDemo();

        app.MapPost("/api/auth/token", (SignInRequest body, HttpContext http, Accounts accounts, SignInLimiter limiter, AccountLog log) =>
        {
            var account = ApiEndpoints.CheckPassword(body, http, accounts, limiter, log, body.ComputerName ?? "Unnamed computer");
            return new SignInResult(accounts.SignIn(account, body.ComputerName ?? "Unnamed computer", isBrowser: false), account.UserName, account.IsAdmin);
        }).ForAnyone().NotInCatalogue().WithMetadata(new ForApps());

        app.MapPost("/api/sync/missing", (List<string> hashes, HttpContext http, Repository repo) =>
            // Files that this person cannot read count as missing, so that the answer does not tell that they are here.
            hashes.Where(BlobStore.IsValidName).Distinct().Where(h => !repo.CanRead(h, http.Viewer())).ToList()).AddEndpointFilter(UpdateEndpoints.RefuseOldApps);

        app.MapPost("/api/sync/push", (SyncBatch batch, HttpContext http, Repository repo) => repo.ApplyPush(batch, http.User().UserName, http.User().IsAdmin)).AddEndpointFilter(UpdateEndpoints.RefuseOldApps);

        app.MapGet("/api/sync/changes", (long cursor, HttpContext http, Repository repo) => repo.GetChanges(cursor, http.Viewer())).AddEndpointFilter(UpdateEndpoints.RefuseOldApps);

        app.MapPut("/api/blobs/{sha}", async (string sha, HttpContext http, Repository repo) =>
        {
            if (!BlobStore.IsValidName(sha)) throw new DeviceRepoException("That is not a valid file number.");
            if (http.Request.ContentLength > ZipLimits.MaxEntryBytes) throw new Refused(413, "The file is larger than 64 MB.");
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            for (int read; (read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0;)
            {
                if (buffer.Length + read > ZipLimits.MaxEntryBytes) throw new Refused(413, "The file is larger than 64 MB.");
                buffer.Write(chunk, 0, read);
            }
            var data = buffer.ToArray();
            if (Identity.Sha256(data) != sha) throw new DeviceRepoException("The file was damaged on the way. Try again.");
            repo.SaveUpload(data, http.User().UserName);
            return Results.NoContent();
        });

        app.MapGet("/api/blobs/{sha}", (string sha, HttpContext http, Repository repo) =>
        {
            if (!(http.IsVisitor() ? repo.IsContentOpenToVisitors(sha) : repo.CanRead(sha, http.Viewer()))) throw new NotFoundException("That file is not on the server.");
            // A visitor's rights can end, and a device can be deleted, so visitors ask again.
            if (!http.IsVisitor()) http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            // Only real pictures are shown by the browser. Anything else is a download, whatever it claims to be.
            return Repository.PictureType(repo.Blobs.ReadStart(sha)) is { } type ? Results.File(repo.Blobs.Find(sha), type) : Results.File(repo.Blobs.Find(sha), "application/octet-stream", sha);
        }).ForVisitors().InDemo();
    }
}

public sealed record SignInRequest(string? UserName, string? Password, string? ComputerName);
