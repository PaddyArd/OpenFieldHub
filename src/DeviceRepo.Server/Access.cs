using DeviceRepo.Core;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

/// <summary>Who may use an address. Without a mark, someone has to be signed in, so a forgotten mark never opens anything.</summary>
internal enum Level
{
    /// <summary>For signing in, and for what the page has to know before that.</summary>
    Anyone,
    /// <summary>Looking at the library. Open without signing in if an administrator has allowed it.</summary>
    Visitor,
    User,
    Administrator,
}

internal static class Access
{
    public static T ForAnyone<T>(this T route) where T : IEndpointConventionBuilder => route.WithMetadata(Level.Anyone);
    public static T ForVisitors<T>(this T route) where T : IEndpointConventionBuilder => route.WithMetadata(Level.Visitor);
    public static T ForAdministrators<T>(this T route) where T : IEndpointConventionBuilder => route.WithMetadata(Level.Administrator);

    /// <summary>Who may use an address if the server is a catalogue. Needed where that is not the same as in a workspace.</summary>
    private sealed record CatalogueLevel(Level? Level);
    public static T InCatalogue<T>(this T route, Level level) where T : IEndpointConventionBuilder => route.WithMetadata(new CatalogueLevel(level));
    public static T NotInCatalogue<T>(this T route) where T : IEndpointConventionBuilder => route.WithMetadata(new CatalogueLevel(null));
    /// <summary>For what only a catalogue has. In a workspace nobody may use it.</summary>
    private sealed class ClosedInWorkspace;
    public static T OnlyInCatalogue<T>(this T route, Level level) where T : IEndpointConventionBuilder => route.WithMetadata(new CatalogueLevel(level), new ClosedInWorkspace());

    /// <summary>Open in a demo, where nobody signs in. Without this mark an address is closed there, so a forgotten one never opens anything.</summary>
    /// <param name="Changes">Whether it changes the library, so that the visitor needs a copy of their own. Null if the method says so.</param>
    private sealed record DemoMark(bool? Changes);
    public static T InDemo<T>(this T route, bool? changes = null) where T : IEndpointConventionBuilder => route.WithMetadata(new DemoMark(changes));

    /// <summary>Whether a request to this address changes the library of a demo. Null if the address is closed there.</summary>
    public static bool? ChangesDemo(HttpContext http) => http.GetEndpoint()?.Metadata.GetMetadata<DemoMark>() is not { } mark ? null
        : mark.Changes ?? !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method));

    /// <summary>How much people who are not administrators may send to this address of a catalogue, if that is more than usual.</summary>
    public sealed record Accepts(long Bytes);

    /// <summary>
    /// The mark sits on the address itself, so it holds however someone writes it. Null means that nobody may use it. What everyone who is
    /// signed in may do in a workspace is closed in a catalogue unless it is marked, so a forgotten mark never opens anything there either.
    /// </summary>
    public static Level? Of(Endpoint? endpoint, bool isCatalogue)
    {
        var level = endpoint?.Metadata.OfType<object>().LastOrDefault(m => m is Level) as Level? ?? Level.User;
        if (!isCatalogue) return endpoint?.Metadata.GetMetadata<ClosedInWorkspace>() is null ? level : null;
        return endpoint?.Metadata.GetMetadata<CatalogueLevel>() is { } mark ? mark.Level : level == Level.User ? null : level;
    }

    // ---------------------------------------------------------------- visitors

    /// <summary>Whether someone only gets to see what visitors see. In a catalogue that is everyone except the administrators.</summary>
    public static bool IsVisitor(this HttpContext http) => http.UserOrNull() is not { } user || !user.IsAdmin && http.RequestServices.GetRequiredService<Repository>().IsCatalogue;

    /// <summary>Visitors get the same answer for a device that was deleted as for one that never was.</summary>
    public static void CheckVisitor(this HttpContext http, Repository repo, params IEnumerable<string> deviceIds)
    {
        if (!http.IsVisitor()) return;
        foreach (var id in deviceIds) if (!repo.IsOpenToVisitors(id)) throw new NotFoundException("That device does not exist.");
    }

    public static DeviceQuery ForVisitor(DeviceQuery query) => query with { DeletedOnly = false, WithoutNotes = true };

    // Each lists what it shows. A field that is added later stays hidden from visitors until someone adds it here.
    public static Revision ForVisitor(Revision r) => new()
    {
        Id = r.Id, DeviceId = r.DeviceId, Variant = r.Variant, Language = r.Language, FileName = r.FileName, Sha256 = r.Sha256, Size = r.Size, Origin = r.Origin, CreatedAt = r.CreatedAt,
        ParentId = r.ParentId, MergedIds = r.MergedIds, Model = r.Model, VendorRevision = r.VendorRevision, CommunityMajor = r.CommunityMajor, CommunityMinor = r.CommunityMinor, CommunityBase = r.CommunityBase, FileDate = r.FileDate, Historical = r.Historical, IsText = r.IsText,
        Warning = r.Warning, Properties = r.Properties, ImageNames = r.ImageNames,
    };

    public static Attachment ForVisitor(Attachment a) => new()
    {
        Id = a.Id, DeviceId = a.DeviceId, Kind = a.Kind, FileName = a.FileName, Sha256 = a.Sha256, Size = a.Size, Url = a.Url, Caption = a.Caption, CreatedAt = a.CreatedAt,
    };

    public static Device ForVisitor(Device d) => new()
    {
        Id = d.Id, Format = d.Format, Vendor = d.Vendor, VendorId = d.VendorId, Model = d.Model, Ident = d.Ident, Network = d.Network, Category = d.Category, CreatedAt = d.CreatedAt, UpdatedAt = d.UpdatedAt,
    };

    public static DeviceDetail ForVisitor(DeviceDetail d) => new(ForVisitor(d.Device), [.. d.Lines.Select(l => l with { Revisions = [.. l.Revisions.Select(ForVisitor)] })], [.. d.Pictures.Select(ForVisitor)], [.. d.Documents.Where(a => !Identity.IsNotes(a.Id)).Select(ForVisitor)])
    {
        Trust = d.Trust.ToDictionary(t => t.Key, t => ForVisitor(t.Value)), Ratings = d.Ratings,
    };

    /// <summary>What is known about a file, but not who said it, nor their reason, which can name people.</summary>
    public static FileTrust ForVisitor(FileTrust t) => new(t.State, null, null, null, t.Signature, t.SignatureText, t.Signer, new(t.Bus.Stated, t.Bus.Typed, null), new(t.Firmware.Stated, t.Firmware.Typed, null));

    // ---------------------------------------------------------------- work that costs much

    private static readonly SemaphoreSlim VisitorWork = new(3);

    /// <summary>Lets only a few visitors at a time make the server build a zip or compare files, so that they cannot keep everyone else waiting.</summary>
    public static RouteHandlerBuilder FewVisitorsAtOnce(this RouteHandlerBuilder route) => route.AddEndpointFilter(async (context, next) =>
    {
        var http = context.HttpContext;
        if (!http.IsVisitor() && !http.RequestServices.GetRequiredService<Repository>().IsDemo) return await next(context);
        http.RequestServices.GetRequiredService<Limits>().CountHeavy(http);
        if (!VisitorWork.Wait(0)) throw new Refused(StatusCodes.Status503ServiceUnavailable, "The server is busy with other visitors. Try again in a moment.");
        // The zip lies on the server's disk until it is sent, so the turn lasts until then.
        http.Response.OnCompleted(() => { VisitorWork.Release(); return Task.CompletedTask; });
        return await next(context);
    });
}

public sealed record ServerSettings(bool? Visitors, int? RecycleDays, int? PublicVersions, int? MostPrivateVersions);

internal static class ManagementEndpoints
{
    /// <summary>The recycle bin for everyone who can sign in, and the settings and the audit trail for administrators.</summary>
    public static void MapManagement(this WebApplication app)
    {
        app.MapGet("/api/recycled", (HttpContext http, Repository repo) => new { days = repo.RecycleDays, items = repo.GetRecycled(http.Viewer()) }).InCatalogue(Level.Administrator).InDemo();
        app.MapPost("/api/recycled/{id}/restore", (string id, HttpContext http, Repository repo) => { repo.RestoreDeleted(id, http.Viewer()); return Results.NoContent(); }).InCatalogue(Level.Administrator).InDemo();

        app.MapGet("/api/audit", (long? before, int? limit, Repository repo) => repo.GetAudit(before, limit ?? 100)).ForAdministrators();
        app.MapGet("/api/audit/{number}/files", (long number, Repository repo) => repo.GetAddedFiles(number)).ForAdministrators();

        app.MapGet("/api/settings", (Repository repo) => new { visitors = repo.IsOpenToAnyone, recycleDays = repo.RecycleDays, publicVersions = repo.PublicVersions, mostPrivateVersions = repo.MostPrivateVersions }).ForAdministrators();
        app.MapPatch("/api/settings", (ServerSettings body, HttpContext http, Repository repo) =>
        {
            var user = http.User().UserName;
            if (repo.IsCatalogue && (body.Visitors, body.PublicVersions, body.MostPrivateVersions) is not (null, null, null))
                throw new DeviceRepoException("A catalogue has no projects, and SERVER_MODE says who can look at it, so these settings are only for a workspace.");
            if (body.RecycleDays is { } days && days != repo.RecycleDays)
            {
                repo.RecycleDays = days;
                repo.Audit(user, "changed a setting", $"Deleted files are kept for {days} {(days == 1 ? "day" : "days")}");
            }
            if (body.PublicVersions is { } open && open != repo.PublicVersions)
            {
                repo.PublicVersions = open;
                repo.Audit(user, "changed a setting", $"Shared projects keep {open} {(open == 1 ? "version" : "versions")}");
            }
            if (body.MostPrivateVersions is { } most && most != repo.MostPrivateVersions)
            {
                repo.MostPrivateVersions = most;
                repo.Audit(user, "changed a setting", $"Private projects keep up to {most} {(most == 1 ? "version" : "versions")}");
            }
            if (body.Visitors is { } visitors && visitors != repo.AllowsVisitors)
            {
                repo.AllowsVisitors = visitors;
                repo.Audit(user, "changed a setting", visitors ? "Looking without signing in was turned on" : "Looking without signing in was turned off");
            }
            return Results.NoContent();
        }).ForAdministrators();
    }
}
