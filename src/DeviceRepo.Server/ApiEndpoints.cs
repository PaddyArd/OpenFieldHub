using System.Text;
using DeviceRepo.Core;
using DeviceRepo.Core.Compare;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.GsdLink;
using DeviceRepo.Core.Reading;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

public sealed record PasswordChange(string? Current, string? New);
public sealed record NewUser(string? UserName, string? Password, bool IsAdmin, bool? SamePerson = null);
public sealed record UserChange(bool? IsAdmin, bool? Disabled, string? Password);
public sealed record TextEdit(string? Text, string? Notes, bool Major = false, List<string>? Seen = null);
public sealed record NoteBody(string? Notes);
public sealed record FirmwareBody(string? Installed);
public sealed record WebLink(string? Url, string? Caption);
public sealed record ProjectAdd(List<string>? DeviceIds, List<string>? RevisionIds);
public sealed record TrustChange(List<string>? RevisionIds, List<string>? DeviceIds, string? State, string? Note);
public sealed record ProjectItems(List<string>? ItemIds);
public sealed record ProjectName(string? Name);
public sealed record ProjectFromPlc(ProjectChanges Project, List<PlcChoice>? Choices);
public sealed record ProjectExport(bool Flat, bool? Pictures, bool? Documents);
public sealed record FileExport(List<string>? AttachmentIds);
public sealed record ExportRequest(List<string>? DeviceIds, DeviceQuery? Query, bool AllRevisions, bool? Pictures, bool? Documents, bool Flat, List<string>? RevisionIds = null);

/// <summary>What the web page uses.</summary>
internal static class ApiEndpoints
{
    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").DisableAntiforgery();

        // ------------------------------------------------------------ signing in
        api.MapPost("/auth/login", (SignInRequest body, HttpContext http, Accounts accounts, SignInLimiter limiter, AccountLog log) =>
        {
            var account = CheckPassword(body, http, accounts, limiter, log, "Web browser");
            StartSession(http, accounts, account);
            return Results.Ok(new { account.UserName, account.IsAdmin });
        }).ForAnyone();
        api.MapPost("/auth/logout", (HttpContext http, Accounts accounts) =>
        {
            if (http.Token() is { } token) accounts.SignOut(token);
            http.Response.Cookies.Delete(Security.Cookie(http), new CookieOptions { Secure = Security.IsSecure(http), Path = "/" });
            return Results.NoContent();
        }).ForAnyone();
        api.MapPost("/me/password", (PasswordChange body, HttpContext http, Accounts accounts, SignInLimiter limiter, AccountLog log) =>
        {
            // Counted apart from signing in, so that wrong tries here do not lock the person out elsewhere.
            var right = limiter.Begin(http.User().UserName, "own password, " + Limits.Network(http.Connection.RemoteIpAddress));
            try { accounts.ChangeOwnPassword(http.User().UserName, body.Current, body.New); }
            catch (WrongPasswordException) { log.WrongOwnPassword(http); throw; }
            catch (DeviceRepoException) { right(); throw; }
            right();
            log.OwnPassword(http);
            StartSession(http, accounts, http.User());
            return Results.NoContent();
        }).InCatalogue(Level.User);
        api.MapGet("/me/computers", (HttpContext http, Accounts accounts) => accounts.Computers(http.User().UserName)).InCatalogue(Level.User);
        api.MapDelete("/me/computers/{id}", (string id, HttpContext http, Accounts accounts) => { accounts.SignOutComputer(http.User().UserName, id); return Results.NoContent(); }).InCatalogue(Level.User);

        var users = api.MapGroup("/users").ForAdministrators();
        users.MapGet("", (Accounts accounts) => accounts.List());
        users.MapPost("", (NewUser body, HttpContext http, Accounts accounts, AccountLog log, Repository repo) =>
        {
            // Projects know their owner by name, so those of a removed user must not pass to someone else without anyone noticing.
            var name = body.UserName?.Trim() ?? "";
            var projects = accounts.Exists(name) ? 0 : repo.CountProjectsOf(name);
            if (projects > 0 && body.SamePerson is null) return Results.Json(new { error = $"An earlier user called {name} left {projects} {(projects == 1 ? "project" : "projects")}. Say whether this is the same person.", projects }, statusCode: 409);
            accounts.Add(name, body.Password, body.IsAdmin);
            if (projects > 0 && body.SamePerson == false) { repo.HandOverProjects(name, http.User().UserName); log.HandedOver(http, name, projects); }
            // The same goes for what the earlier one deleted.
            if (body.SamePerson != true) { repo.ForgetWhoDeleted(name); repo.ForgetSubmitter(name); }
            log.Added(http, body);
            return Results.NoContent();
        });
        users.MapPatch("/{name}", (string name, UserChange body, HttpContext http, Accounts accounts, AccountLog log) =>
        {
            if (IsSelf(http, name) && (body.IsAdmin == false || body.Disabled == true)) throw new DeviceRepoException("You cannot take away your own access.");
            accounts.Change(name, body.IsAdmin, body.Disabled, body.Password);
            log.Changed(http, name, body);
            return Results.NoContent();
        });
        users.MapDelete("/{name}", (string name, HttpContext http, Accounts accounts, AccountLog log, Repository repo) =>
        {
            if (IsSelf(http, name)) throw new DeviceRepoException("You cannot remove yourself.");
            accounts.Remove(name);
            repo.ForgetSubmitter(name);
            log.Removed(http, name);
            return Results.NoContent();
        });

        // ------------------------------------------------------------ devices
        // Filters come as repeated parameters, for example ?vendor=ABB&vendor=Festo.
        static DeviceQuery Query(HttpContext http)
        {
            var q = http.Request.Query;
            List<string> Many(string key) => [.. q[key].OfType<string>().Where(v => v.Length > 0)];
            int Number(string key, int normal) => int.TryParse(q[key], out var n) ? n : normal;
            var query = new DeviceQuery
            {
                Text = q["text"], Formats = Many("format"), Vendors = Many("vendor"), Networks = Many("network"), Categories = Many("category"), Languages = Many("language"), Trust = Many("trust"),
                WithPicture = q["picture"] == "true", WithDocument = q["document"] == "true", ModifiedOnly = q["modified"] == "true", ConflictsOnly = q["conflicts"] == "true", DeletedOnly = q["deleted"] == "true",
                Sort = q["sort"].ToString() is { Length: > 0 } s ? s : "vendor", Offset = Number("offset", 0), Limit = Number("limit", 100),
            };
            return http.IsVisitor() ? Access.ForVisitor(query) : query;
        }
        api.MapGet("/facets", (HttpContext http, Repository repo) => new { facets = repo.GetFacets(Query(http)), formats = FormatCodes.All.Select(f => new { f.Code, f.Description }) }).ForVisitors().InDemo();
        api.MapGet("/devices", (HttpContext http, Repository repo) => repo.Search(Query(http))).ForVisitors().InDemo();
        api.MapGet("/devices/{id}", (string id, HttpContext http, Repository repo) =>
        {
            http.CheckVisitor(repo, id);
            var detail = repo.GetDevice(id);
            if (repo.IsCatalogue) detail = detail with { Ratings = repo.GetRatings(detail, http.UserOrNull()?.UserName) };
            if (http.IsVisitor()) return (object)Access.ForVisitor(detail);
            var (device, lines, pictures, documents) = detail;
            return new { device, lines, pictures, documents, trust = detail.Trust, ratings = detail.Ratings, notes = DeviceNotes.Read(device.Notes) };
        }).ForVisitors().InDemo();
        api.MapPost("/notes/preview", (NoteBody body) => { DeviceNotes.Check(body.Notes); return DeviceNotes.Read(body.Notes); }).InCatalogue(Level.Administrator).InDemo(changes: false);
        api.MapPatch("/devices/{id}", (string id, DeviceChanges body, HttpContext http, Repository repo) => repo.UpdateDevice(id, body, http.User().UserName)).InCatalogue(Level.Administrator).InDemo();
        api.MapDelete("/devices/{id}", (string id, HttpContext http, Repository repo) => { repo.SetDeviceDeleted(id, true, http.User().UserName); return Results.NoContent(); }).InCatalogue(Level.Administrator).InDemo();
        api.MapPost("/devices/{id}/restore", (string id, HttpContext http, Repository repo) => { repo.RestoreDeleted(id, http.Viewer()); return Results.NoContent(); }).InCatalogue(Level.Administrator).InDemo();

        api.MapPost("/import", async (HttpContext http, Repository repo) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            return repo.Import(await ReadFiles(form.Files), new ImportOptions
            {
                Author = http.User().UserName, Notes = form["notes"], DeviceId = Value(form, "deviceId"), Variant = Value(form, "variant"), Vendor = Value(form, "vendor"),
                Model = Value(form, "model"), Ident = Value(form, "ident"), Modified = form["modified"] == "true", Major = form["major"] == "true", MayPutBack = http.User().IsAdmin,
            });
        }).InCatalogue(Level.Administrator);

        // ------------------------------------------------------------ revisions
        static Revision Shown(string id, HttpContext http, Repository repo)
        {
            var revision = repo.GetRevision(id);
            http.CheckVisitor(repo, revision.DeviceId);
            return http.IsVisitor() ? Access.ForVisitor(revision) : revision;
        }
        api.MapGet("/revisions/{id}/text", (string id, HttpContext http, Repository repo, Limits limits) =>
        {
            var revision = Shown(id, http, repo);
            limits.CheckSize(http, Limits.MostToShow, revision.Sha256);
            var text = repo.GetText(revision);
            return new { revision, text.Text, text.EncodingName };
        }).ForVisitors().InDemo();
        api.MapGet("/revisions/{id}/file", (string id, HttpContext http, Repository repo) =>
        {
            var revision = Shown(id, http, repo);
            return Results.File(repo.Blobs.Find(revision.Sha256), "application/octet-stream", revision.FileName);
        }).ForVisitors().InDemo();
        api.MapPost("/revisions/{id}/export", (string id, FileExport body, HttpContext http, Repository repo) =>
            ZipFile(http, Path.GetFileNameWithoutExtension(Shown(id, http, repo).FileName) + ".zip", file => repo.ExportFile(id, [.. (body.AttachmentIds ?? []).Where(a => !http.IsVisitor() || !Identity.IsNotes(a))], file))).ForVisitors().FewVisitorsAtOnce().InDemo(changes: false);
        api.MapPost("/revisions/{id}/edit", (string id, TextEdit body, HttpContext http, Repository repo) => repo.SaveText(id, body.Text ?? "", body.Notes, http.User().UserName, body.Major, body.Seen)).InCatalogue(Level.Administrator).InDemo();
        api.MapPost("/revisions/{id}/restore", (string id, HttpContext http, Repository repo) => repo.Restore(id, http.User().UserName)).InCatalogue(Level.Administrator).InDemo();
        api.MapPost("/revisions/{id}/resolve", (string id, NoteBody body, HttpContext http, Repository repo) => repo.ResolveConflict(id, body.Notes, http.User().UserName)).InCatalogue(Level.Administrator).InDemo();
        api.MapDelete("/revisions/{id}", (string id, HttpContext http, Repository repo) => { repo.DeleteRevision(id, http.User().UserName); return Results.NoContent(); }).InCatalogue(Level.Administrator).InDemo();
        // ------------------------------------------------------------ where files come from, and what they fit
        api.MapPost("/trust", (TrustChange body, HttpContext http, Repository repo) => new
        {
            changed = body.DeviceIds is { Count: > 0 } devices ? repo.SetDeviceTrust(devices, body.State, body.Note, http.User().UserName, http.User().IsAdmin)
                : repo.SetTrust(body.RevisionIds ?? [], body.State, body.Note, http.User().UserName, http.User().IsAdmin),
        }).InCatalogue(Level.Administrator).InDemo();
        api.MapPost("/revisions/{id}/compatibility", (string id, CompatibilityChanges body, HttpContext http, Repository repo) => { repo.SetCompatibility(id, body, http.User().UserName); return Results.NoContent(); }).InCatalogue(Level.Administrator).InDemo();
        api.MapGet("/signers", (Repository repo) => repo.GetSigners()).ForAdministrators();
        api.MapPost("/signers/{fingerprint}", (string fingerprint, HttpContext http, Repository repo) => { repo.TrustSigner(fingerprint, http.User().UserName); return Results.NoContent(); }).ForAdministrators();
        api.MapDelete("/signers/{fingerprint}", (string fingerprint, HttpContext http, Repository repo) => { repo.DistrustSigner(fingerprint, http.User().UserName); return Results.NoContent(); }).ForAdministrators();
        api.MapGet("/compare", (string left, string right, bool? ignoreWhitespace, HttpContext http, Repository repo, Limits limits) =>
        {
            var (a, b) = (Shown(left, http, repo), Shown(right, http, repo));
            limits.CheckSize(http, Limits.MostToCompare, a.Sha256, b.Sha256);
            return new { left = a, right = b, result = FileComparer.Compare(a.FileName, repo.GetContent(a), b.FileName, repo.GetContent(b), ignoreWhitespace ?? true) };
        }).ForVisitors().FewVisitorsAtOnce().InDemo();

        // ------------------------------------------------------------ pictures and documents
        api.MapPost("/devices/{id}/pictures", async (string id, HttpContext http, Repository repo) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            foreach (var file in await ReadFiles(form.Files)) repo.AddPicture(id, file.Name, file.Data, Value(form, "caption"), http.User().UserName, http.User().IsAdmin);
            return repo.GetDevice(id);
        }).InCatalogue(Level.Administrator);
        api.MapPost("/devices/{id}/pictures/link", (string id, WebLink body, HttpContext http, Repository repo) => repo.LinkPicture(id, body.Url ?? "", body.Caption, http.User().UserName, http.User().IsAdmin)).InCatalogue(Level.Administrator);
        api.MapPost("/devices/{id}/documents", async (string id, HttpContext http, Repository repo) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            foreach (var file in await ReadFiles(form.Files)) repo.AddDocument(id, file.Name, file.Data, Value(form, "title"), http.User().UserName, http.User().IsAdmin);
            return repo.GetDevice(id);
        }).InCatalogue(Level.Administrator);
        api.MapPost("/devices/{id}/documents/link", (string id, WebLink body, HttpContext http, Repository repo) => repo.LinkDocument(id, body.Url ?? "", body.Caption, http.User().UserName, http.User().IsAdmin)).InCatalogue(Level.Administrator);
        static Attachment ShownAttachment(string id, HttpContext http, Repository repo)
        {
            var attachment = repo.GetAttachment(id);
            http.CheckVisitor(repo, attachment.DeviceId);
            if (http.IsVisitor() && Identity.IsNotes(id)) throw new NotFoundException("That file is no longer in the library.");
            return http.IsVisitor() ? Access.ForVisitor(attachment) : attachment;
        }
        api.MapGet("/attachments/{id}", (string id, HttpContext http, Repository repo) =>
        {
            var attachment = ShownAttachment(id, http, repo);
            var device = repo.GetDevice(attachment.DeviceId).Device;
            return new { attachment, device = http.IsVisitor() ? Access.ForVisitor(device) : device, reader = Reader.For(attachment.FileName) };
        }).ForVisitors().InDemo();
        api.MapGet("/attachments/{id}/file", (string id, bool? view, HttpContext http, Repository repo) =>
        {
            var attachment = ShownAttachment(id, http, repo);
            var sha = attachment.Sha256 ?? throw new DeviceRepoException("This is a link to another site, not a file.");
            var file = repo.Blobs.Find(sha);
            if (view != true || Reader.For(attachment.FileName, repo.Blobs.ReadStart(sha)) != ReaderKind.Pdf) return Results.File(file, "application/octet-stream", attachment.FileName);
            // The browser's own reader shows a PDF. It runs apart from this page, and nothing else is ever sent as something to show.
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; object-src 'self'; frame-ancestors 'self'";
            http.Response.Headers.ContentDisposition = "inline; filename*=UTF-8''" + Uri.EscapeDataString(attachment.FileName);
            return Results.File(file, "application/pdf");
        }).ForVisitors().InDemo();
        api.MapGet("/attachments/{id}/text", (string id, HttpContext http, Repository repo, Limits limits) =>
        {
            var attachment = ShownAttachment(id, http, repo);
            limits.CheckSize(http, Limits.MostToShow, attachment.Sha256);
            var data = repo.Blobs.Read(attachment.Sha256 ?? throw new DeviceRepoException("This is a link to another site, not a file."));
            var kind = Reader.For(attachment.FileName, data);
            if (kind is not (ReaderKind.Markdown or ReaderKind.Text)) throw new DeviceRepoException("This file cannot be shown as text. Download it instead.");
            var text = TextCodec.Decode(data).Text;
            return new { text = kind == ReaderKind.Text ? text : null, blocks = kind == ReaderKind.Markdown ? MarkdownDocument.Read(text) : null };
        }).ForVisitors().InDemo();
        api.MapDelete("/attachments/{id}", (string id, HttpContext http, Repository repo) => { repo.DeleteAttachment(id, http.User().UserName); return Results.NoContent(); }).InCatalogue(Level.Administrator).InDemo();

        // ------------------------------------------------------------ export
        static List<string> Devices(ExportRequest body, HttpContext http, Repository repo)
        {
            if (body.DeviceIds is { Count: > 0 } chosen) { http.CheckVisitor(repo, chosen); return chosen; }
            if (body.Query is not { } query) return [];
            return repo.Search((http.IsVisitor() ? Access.ForVisitor(query) : query) with { Offset = 0, Limit = 5000 }).Items.Select(d => d.Id).ToList();
        }
        api.MapPost("/export/supporting", (ExportRequest body, HttpContext http, Repository repo) => repo.GetSupporting(Devices(body, http, repo), http.IsVisitor())).ForVisitors().InDemo(changes: false);
        // What the basket of the web page shows. Devices that are gone, or that a visitor may not see, are left out instead of refused.
        api.MapPost("/export/basket", (ExportRequest body, HttpContext http, Repository repo) =>
        {
            if (body.DeviceIds is not { Count: <= 1000 } ids) throw new DeviceRepoException("A basket holds up to 1000 devices.");
            return ids.Distinct().Where(id => http.IsVisitor() ? repo.IsOpenToVisitors(id) : repo.HasDevice(id)).Select(repo.GetDevice).Select(d => new
            {
                device = new { d.Device.Id, d.Device.Vendor, d.Device.Model, d.Device.Ident, d.Device.Format },
                lines = d.Lines.Select(l => new
                {
                    l.Variant, l.Language, l.CurrentId,
                    revisions = l.Revisions.Select(r => new { r.Id, r.FileName, r.Origin, r.CreatedAt, r.SourceVersion, r.CommunityVersion, r.CommunityBase, notes = http.IsVisitor() ? null : r.Notes }),
                }),
            }).ToList();
        }).ForVisitors().FewVisitorsAtOnce().InDemo(changes: false);
        api.MapPost("/export", (ExportRequest body, HttpContext http, Repository repo, Limits limits) =>
        {
            var ids = Devices(body, http, repo);
            if (ids.Count == 0) throw new DeviceRepoException("Choose at least one device to export.");
            var options = new ExportOptions { AllRevisions = body.AllRevisions, Chosen = body.RevisionIds ?? [], Pictures = body.Pictures ?? true, Documents = body.Documents ?? true, Flat = body.Flat, Anonymous = http.IsVisitor() };
            limits.CheckExport(http, ids, options);
            return ZipFile(http, $"device-files-{DateTime.UtcNow:yyyy-MM-dd}.zip", file => repo.Export(ids, file, options));
        }).ForVisitors().FewVisitorsAtOnce().InDemo(changes: false);

        // ------------------------------------------------------------ projects
        api.MapGet("/projects", (HttpContext http, Repository repo) => repo.ListProjects(http.Viewer())).InDemo();
        api.MapPost("/projects", (ProjectChanges body, HttpContext http, Repository repo) => repo.CreateProject(body, http.Viewer())).InDemo();
        api.MapPost("/projects/import", async (HttpContext http, Repository repo) =>
        {
            var files = await ReadFiles((await http.Request.ReadFormAsync(http.RequestAborted)).Files);
            return repo.ImportProject((files.FirstOrDefault() ?? throw new DeviceRepoException("Choose a project package.")).Data, http.Viewer());
        });
        // The PLC project is read and dropped. What was chosen comes back in a second request.
        api.MapPost("/projects/from-plc/read", async (HttpContext http, Repository repo) =>
            repo.ReadPlcProject((await ReadFiles((await http.Request.ReadFormAsync(http.RequestAborted)).Files)).FirstOrDefault() ?? throw new DeviceRepoException("Choose a PLC project.")));
        api.MapPost("/projects/from-plc", (ProjectFromPlc body, HttpContext http, Repository repo) => repo.CreatePlcProject(body.Project, body.Choices ?? [], http.Viewer()));
        api.MapGet("/projects/{id}", (string id, HttpContext http, Repository repo) => repo.GetProject(id, http.Viewer())).InDemo();
        api.MapPatch("/projects/{id}", (string id, ProjectChanges body, HttpContext http, Repository repo) => repo.ChangeProject(id, body, http.Viewer())).InDemo();
        api.MapDelete("/projects/{id}", (string id, HttpContext http, Repository repo) => { repo.DeleteProject(id, http.Viewer()); return Results.NoContent(); }).InDemo();
        api.MapPost("/projects/{id}/copy", (string id, ProjectName body, HttpContext http, Repository repo) => repo.CopyProject(id, body.Name, http.Viewer())).InDemo();
        api.MapPost("/projects/{id}/add", (string id, ProjectAdd body, HttpContext http, Repository repo) =>
            new { added = repo.AddDevicesToProject(id, body.DeviceIds ?? [], http.Viewer()) + repo.AddRevisionsToProject(id, body.RevisionIds ?? [], http.Viewer()) }).InDemo();
        api.MapPost("/projects/{id}/files", async (string id, HttpContext http, Repository repo) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            foreach (var file in await ReadFiles(form.Files)) repo.AddFileToProject(id, file.Name, file.Data, Value(form, "note"), http.Viewer());
            return Results.NoContent();
        });
        api.MapPost("/projects/{id}/remove", (string id, ProjectItems body, HttpContext http, Repository repo) => { repo.RemoveFromProject(id, body.ItemIds ?? [], http.Viewer()); return Results.NoContent(); }).InDemo();
        api.MapPost("/projects/{id}/update", (string id, ProjectItems body, HttpContext http, Repository repo) => new { updated = repo.UpdateProjectFiles(id, body.ItemIds, http.Viewer()) }).InDemo();
        api.MapPost("/projects/{id}/items/{item}/choose", (string id, string item, bool? keepAll, HttpContext http, Repository repo) => { repo.ChooseProjectFile(id, item, keepAll ?? false, http.Viewer()); return Results.NoContent(); }).InDemo();
        api.MapPost("/projects/{id}/items/{item}/firmware", (string id, string item, FirmwareBody body, HttpContext http, Repository repo) => { repo.SetInstalledFirmware(id, item, body.Installed, http.Viewer()); return Results.NoContent(); }).InDemo();
        api.MapPost("/projects/{id}/items/{item}/note", (string id, string item, NoteBody body, HttpContext http, Repository repo) => { repo.SetProjectNote(id, item, body.Notes, http.Viewer()); return Results.NoContent(); }).InDemo();
        api.MapGet("/projects/{id}/items/{item}/file", (string id, string item, HttpContext http, Repository repo) =>
        {
            var (file, content) = repo.GetProjectFile(id, item, http.Viewer());
            return Results.Bytes(content, "application/octet-stream", file.FileName);
        }).InDemo();
        api.MapPost("/projects/{id}/export", (string id, ProjectExport body, HttpContext http, Repository repo) =>
            ZipFile(http, Repository.Safe(repo.GetProject(id, http.Viewer()).Project.Name) + ".zip", file => repo.ExportProject(id, file, body.Flat, body.Pictures ?? true, body.Documents ?? true, http.Viewer()))).InDemo(changes: false).FewVisitorsAtOnce();
        api.MapGet("/projects/{id}/supporting", (string id, HttpContext http, Repository repo) => { repo.GetProject(id, http.Viewer()); return repo.GetSupporting([id]); }).InDemo();

        // ------------------------------------------------------------ DP/PA-Link and Y-Link
        api.MapGet("/link", (Repository repo) =>
        {
            var available = repo.AvailableLinks();
            return LinkBuilder.Variants.Select(v => new { kind = v.Kind.ToString(), v.Label, v.OrderNumbers, v.TemplateName, v.OutputName, v.IsPa, available = available.Contains(v.Kind) });
        });
        api.MapPost("/link/templates", async (HttpContext http, Repository repo) =>
            new { added = repo.AddLinkTemplates(await ReadFiles((await http.Request.ReadFormAsync(http.RequestAborted)).Files), http.User().UserName) });
        api.MapPost("/link/build", async (HttpContext http, Repository repo) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (!Enum.TryParse<LinkKind>(form["kind"], out var kind) || !Enum.IsDefined(kind)) throw new DeviceRepoException("Choose a link module.");
            var existing = (await ReadFiles(form.Files)).FirstOrDefault();
            var result = repo.BuildLink(kind, form["revisionId"].OfType<string>(), new DeviceRepo.Core.GsdLink.LinkOptions { RecogniseCurrentC1Keyword = form["currentC1"] == "true" }, existing);
            return new
            {
                result.FileName, content = result.Content is null ? null : Convert.ToBase64String(result.Content),
                text = result.Content is null ? null : Encoding.Latin1.GetString(result.Content),
                messages = result.Messages.Select(m => new { level = m.Level.ToString().ToLowerInvariant(), m.FileName, m.Text }),
            };
        });
    }

    public static Account CheckPassword(SignInRequest body, HttpContext http, Accounts accounts, SignInLimiter limiter, AccountLog log, string computer)
    {
        RequireEncryption(http);
        var (name, address) = (body.UserName?.Trim() ?? "", Limits.Network(http.Connection.RemoteIpAddress));
        using var turn = http.RequestServices.GetRequiredService<Limits>().BeginPassword(accounts.HasSignedInFrom(name, address));
        Action right;
        try { right = limiter.Begin(name, address); }
        catch (TooManyTriesException) { log.Blocked(http, name); throw; }
        if (accounts.Check(name, body.Password ?? "", out var waits) is { } account)
        {
            right();
            accounts.SignedInFrom(account.UserName, address);
            log.SignedIn(http, account.UserName, computer);
            return account;
        }
        // Only told to someone with the right password.
        if (waits) { right(); throw new Refused(403, "Your account waits for an administrator to approve it. You can sign in after that."); }
        log.Refused(http, name);
        throw new Refused(401, "The user name or password is not correct.");
    }

    /// <summary>Over the internet, a password may not go unencrypted even once.</summary>
    internal static void RequireEncryption(HttpContext http)
    {
        if (Security.IsExposed(http) && http.RequestServices.GetRequiredService<Repository>().IsCatalogue)
            throw new Refused(400, "This connection is not encrypted. Open the https address of this server to sign in. Behind a reverse proxy, the server needs the setting TRUSTED_PROXY.");
    }

    internal static string Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "";

    internal static void StartSession(HttpContext http, Accounts accounts, Account account) =>
        http.Response.Cookies.Append(Security.Cookie(http), accounts.SignIn(account, "Web browser", isBrowser: true), new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = Security.IsSecure(http),
            Path = "/", MaxAge = TimeSpan.FromDays(14),
        });

    /// <summary>Goes through a temporary file, so that a large export does not fill the memory.</summary>
    internal static IResult ZipFile(HttpContext http, string name, Action<Stream> write)
    {
        var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        http.Response.RegisterForDispose(file);
        write(file);
        file.Position = 0;
        return Results.Stream(file, "application/zip", name);
    }

    private static bool IsSelf(HttpContext http, string name) => string.Equals(http.User().UserName, name, StringComparison.OrdinalIgnoreCase);
    private static string? Value(IFormCollection form, string key) => form[key].ToString() is { Length: > 0 } s ? s : null;

    internal static async Task<List<InputFile>> ReadFiles(IFormFileCollection files)
    {
        var result = new List<InputFile>();
        foreach (var file in files)
        {
            var data = new byte[file.Length];
            await using (var stream = file.OpenReadStream()) await stream.ReadExactlyAsync(data);
            result.Add(new InputFile(Path.GetFileName(file.FileName.Replace('\\', '/')), data));
        }
        return result;
    }
}
