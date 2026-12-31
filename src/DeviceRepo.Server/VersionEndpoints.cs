using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using DeviceRepo.Core.Sync;

namespace DeviceRepo.Server;

public sealed record NewVersion(bool Major, string? Comment);
public sealed record VersionRestore(bool SaveFirst);
public sealed record ReasonBody(string? Reason);
public sealed record Decision(bool Delete, string? Answer);
public sealed record OwnSettingsChange(int? PrivateVersions);

/// <summary>Versions of projects, and requests to delete a shared project. The web page and the apps use the same addresses.</summary>
internal static class VersionEndpoints
{
    public static OwnSettings OwnSettings(this Repository repo, string user) => new(repo.GetPrivateVersions(user), repo.MostPrivateVersions);

    public static void MapVersions(this WebApplication app)
    {
        var versions = app.MapGroup("/api/projects/{id}/versions");
        versions.MapGet("", (string id, HttpContext http, Repository repo) => repo.GetVersions(id, http.Viewer())).InDemo();
        versions.MapPost("", (string id, NewVersion body, HttpContext http, Repository repo) => new { number = repo.SaveVersion(id, body.Major, body.Comment, http.Viewer()).Number }).InDemo();
        versions.MapGet("/{version}", (string id, string version, HttpContext http, Repository repo) => repo.GetVersion(id, version, http.Viewer())).InDemo();
        versions.MapDelete("/{version}", (string id, string version, HttpContext http, Repository repo) => { repo.DeleteVersion(id, version, http.Viewer()); return Results.NoContent(); }).ForAdministrators().NotInCatalogue();
        versions.MapPost("/{version}/restore", (string id, string version, VersionRestore body, HttpContext http, Repository repo) => { repo.RestoreVersion(id, version, body.SaveFirst, http.Viewer()); return Results.NoContent(); }).InDemo();
        versions.MapPost("/{version}/export", (string id, string version, ProjectExport body, HttpContext http, Repository repo) =>
        {
            var detail = repo.GetVersion(id, version, http.Viewer());
            return ApiEndpoints.ZipFile(http, Repository.Safe($"{detail.Project.Name} {detail.Version}") + ".zip", file => repo.ExportProject(id, file, body.Flat, body.Pictures ?? true, body.Documents ?? true, http.Viewer(), version));
        }).InDemo(changes: false).FewVisitorsAtOnce();

        app.MapPost("/api/projects/{id}/deletion-request", (string id, ReasonBody body, HttpContext http, Repository repo) => { repo.RequestDeletion(id, body.Reason, http.Viewer()); return Results.NoContent(); });
        app.MapGet("/api/deletion-requests", (HttpContext http, Repository repo) => repo.GetDeletionRequests(http.Viewer())).InDemo();
        app.MapDelete("/api/deletion-requests/{id}", (string id, HttpContext http, Repository repo) => { repo.DismissRequest(id, http.Viewer()); return Results.NoContent(); });
        app.MapPost("/api/deletion-requests/{id}/decide", (string id, Decision body, HttpContext http, Repository repo) => { repo.DecideDeletion(id, body.Delete, body.Answer, http.Viewer()); return Results.NoContent(); }).ForAdministrators().NotInCatalogue();

        app.MapGet("/api/me/settings", (HttpContext http, Repository repo) => repo.OwnSettings(http.User().UserName));
        app.MapPatch("/api/me/settings", (OwnSettingsChange body, HttpContext http, Repository repo) =>
        {
            if (body.PrivateVersions is { } n) repo.SetPrivateVersions(http.User().UserName, n);
            return Results.NoContent();
        });
    }
}
