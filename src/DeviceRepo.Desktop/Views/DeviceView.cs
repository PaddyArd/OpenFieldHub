using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DeviceRepo.Core;
using DeviceRepo.Core.Formats;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

internal sealed class DeviceView : UserControl, IRefreshable
{
    private readonly MainWindow _main;
    private readonly string _id;
    private readonly List<string> _compare = [];
    private Dictionary<string, FileTrust> _trust = [];
    private Repository Repo => _main.State.Repository;

    public DeviceView(MainWindow main, string id) { (_main, _id) = (main, id); Refresh(); }

    public void Refresh()
    {
        _compare.Clear();
        var detail = Repo.GetDevice(_id);
        var (d, lines, pictures, documents) = detail;
        _trust = detail.Trust;
        var state = _main.State;
        var compare = Ui.Button("Compare selected", () => CompareSelected(), "compare"); compare.IsVisible = false;
        var head = Head(Lead(Ui.Button(null, _main.GoBack, "back", "plain", "Back"), Text(Name(d), "h1", true)), d.Deleted ? Tag("Deleted", "bad") : null, compare,
            !state.ChoosesOffline || d.Deleted ? null : OfflineButton(), Ui.Button("Add to project", () => Dialogs.AddToProject(_main, [_id], []), "project"), Ui.Button("Add to basket", () => BasketView.Add(_main, [_id]), "basket", tip: "Collect devices, and export them together"), Ui.Button("Export", () => Dialogs.Export(_main, [_id]), "export"), Ui.Button("Edit details", () => EditDetails(d), "edit"),
            d.Deleted ? !state.CanPutBack(d) ? null : Ui.Button("Put back", () => { Repo.SetDeviceDeleted(_id, false, state.Author); Refresh(); }) : Ui.Button(null, async () =>
            {
                if (!await Dialogs.Confirm(this, "Delete this device?", $"{Name(d)} and its history will leave the library here{(state.Settings.Server is null ? "" : " and, after a sync, everywhere else")}. You can restore it from the recycle bin.", "Delete")) return;
                Repo.SetDeviceDeleted(_id, true, state.Author); _main.GoBack();
            }, "trash", "plain", "Delete this device"));
        var block = Block(4, ("Vendor", d.Vendor, ""), ("Vendor number", d.VendorId, "mono"), ("Ident number", d.Ident, "mono"), ("Format", d.Format, "format"),
            ("Device type", d.Category, ""), ("Network", d.Network, ""), ("Added", Join(", ", Date(d.CreatedAt), d.CreatedBy), ""), ("Changed", Join(", ", Date(d.UpdatedAt), d.UpdatedBy), ""));

        var current = lines.Count == 0 ? null : lines[0].Revisions.First(r => r.Id == lines[0].CurrentId);
        var left = Col(14, [.. lines.Select(l => (Control)Line(l, compare)), NotesPanel(d)]);
        var right = Col(14, PicturePanel(pictures, current), DocumentPanel([.. documents.Where(a => a.Url is null)]), LinkPanel([.. documents.Where(a => a.Url is not null)]),
            current is not { Properties.Count: > 0 } ? null : Panel(Text("From the file", "h2"), Properties(current), 14));
        Content = Page(head, block, new TwoColumns(left, right));
    }

    /// <summary>The older one goes on the left, whichever was ticked first.</summary>
    private void CompareSelected()
    {
        var pair = _compare.Select(Repo.GetRevision).OrderBy(r => r.CreatedAt).ToList();
        _main.ShowCompare(pair[0].Id, pair[1].Id);
    }

    /// <summary>Main column and a side column, which moves below in a narrow window.</summary>
    private sealed class TwoColumns : Grid
    {
        public TwoColumns(Control left, Control right)
        {
            Children.Add(left); Children.Add(right);
            SizeChanged += (_, e) => Arrange(e.NewSize.Width);
            Arrange(1000);
        }
        private void Arrange(double width)
        {
            var side = width > 800;
            var room = side ? Math.Clamp(Math.Round(width * 0.26), 300, 520) : 0;
            if (side == (ColumnDefinitions.Count == 3) && (!side || ColumnDefinitions[2].Width.Value == room)) return;
            ColumnDefinitions = new(side ? $"*,16,{room:0}" : "*"); RowDefinitions = new(side ? "Auto" : "Auto,14,Auto");
            SetColumn(Children[1], side ? 2 : 0); SetRow(Children[1], side ? 0 : 2);
        }
    }

    private Border Line(RevisionLine l, Button compare)
    {
        var head = Head(Wrap(Text(l.Variant.Length > 0 ? l.Variant : "File", "h2"), Tag(Language(l.Language)), l.Conflict ? Tag("Conflict", "bad") : null, Text(Plural(l.Revisions.Count, "revision"), "muted small")), Ui.Button("Add revision", () => AddRevision(l), "upload"));
        var body = new StackPanel();
        if (l.Conflict) body.Children.Add(Note("error", "Two people changed the same version at the same time. Compare the versions, then choose the one to keep. The other stays in the history."));
        foreach (var version in l.Revisions.GroupBy(r => r.SourceVersion))
        {
            var (files, edits) = (version.Where(r => r.Origin != Origins.Modified).ToList(), version.Where(r => r.Origin == Origins.Modified).ToList());
            var heading = Wrap(Text(VendorVersion(version.Key), "h2"), files.Count == 0 ? Text("The vendor's file is not in the library", "muted small") : null);
            heading.Margin = new Thickness(14, 12, 10, 4);
            body.Children.Add(heading);
            foreach (var r in files) body.Children.Add(Entry(r));
            if (edits.Count == 0) continue;
            var variants = new StackPanel { Margin = new Thickness(26, 0, 0, 0), Children = { new Border { Padding = new Thickness(14, 9, 10, 2), Child = Text("Community variants", "muted small") } } };
            foreach (var r in edits) variants.Children.Add(Entry(r));
            body.Children.Add(variants);
        }
        return Panel(head, body);

        Panel Entry(Revision r)
        {
            var isCurrent = r.Id == l.CurrentId;
            var choice = l.Conflict && l.HeadIds.Contains(r.Id);
            var tick = new CheckBox { Content = Text(r.FileName, "mono", true) };
            tick.IsCheckedChanged += (_, _) => { if (tick.IsChecked == true) _compare.Add(r.Id); else _compare.Remove(r.Id); compare.IsVisible = _compare.Count == 2; };
            ToolTip.SetTip(tick, "Tick two revisions to compare them");
            var facts = Join("  ·  ", r.VendorRevision is null ? null : "Revision " + r.VendorRevision, r.FileDate, Size(r.Size), Date(r.CreatedAt), r.Author);
            var text = Col(2, Wrap(tick, isCurrent && !choice ? Tag("Current", "current") : null, choice ? Tag("Choose", "bad") : null, r.Origin == Origins.Modified ? Tag(r.CommunityVersion is { } own ? "Community v" + own : "Edited") : null, TrustTag(_trust[r.Id].State), Here(r.Sha256)),
                Text(facts, "muted small", true), r.Notes is null ? null : Text(r.Notes, wrap: true), r.Warning is null ? null : Text(r.Warning, "muted small", true), TrustDetails(_trust[r.Id]));
            var acts = Head(text,
                choice ? Ui.Button("Keep this one", () => { Repo.ResolveConflict(r.Id, null, _main.State.Author); Refresh(); }, null, "primary") : null,
                r.IsText ? Ui.Button("View", () => _main.ShowFile(r.Id, false), null, "plain") : null, r.IsText ? Ui.Button("Edit", () => _main.ShowFile(r.Id, true), null, "plain") : null,
                Ui.Button("Source", async () => { if (await TrustDialogs.Set(this, _main.State, _trust[r.Id].State, _trust[r.Id].Note, false, (s, n) => Repo.SetTrust([r.Id], s, n, _main.State.Author, _main.State.MayVerify))) Refresh(); }, null, "plain", "Say where this file comes from"),
                Ui.Button("Fits", async () => { if (await TrustDialogs.Fits(this, r, _trust[r.Id], c => Repo.SetCompatibility(r.Id, c, _main.State.Author))) Refresh(); }, null, "plain", "Enter the bus revision and firmware that this file is for"),
                Ui.Button("Save as", () => Dialogs.SaveRevision(_main, r), null, "plain"), Ui.Button("Add to basket", () => BasketView.AddVersion(_main, r), null, "plain", "Collect this version, to export it together with others"), Ui.Button("Add to project", () => Dialogs.AddToProject(_main, [], [r.Id]), null, "plain"),
                r.Origin == Origins.Modified && !l.EndIds.Contains(r.Id) && !l.Conflict ? Ui.Button("Restore", () => { Repo.Restore(r.Id, _main.State.Author); _main.Toast("Restored as the latest variant of its version."); Refresh(); }, null, "plain") : null,
                Ui.Button(null, async () => { if (await Dialogs.Confirm(this, "Delete this revision?", $"{r.FileName} from {Date(r.CreatedAt)} will leave the history.{InBin}", "Delete")) { Repo.DeleteRevision(r.Id, _main.State.Author); Refresh(); } }, "trash", "plain", "Delete this revision"));
            var item = new Border { Padding = new Thickness(11, 9, 10, 9), BorderThickness = new Thickness(3, 0, 0, 1), Child = acts };
            item[!Border.BorderBrushProperty] = Resource("Line");
            var bar = new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left };
            if (isCurrent) bar[!Border.BackgroundProperty] = Resource("Accent");
            return new Panel { Children = { item, bar } };
        }
    }

    /// <summary>The lines about source and compatibility below a revision.</summary>
    private Control TrustDetails(FileTrust t)
    {
        var said = Join(": ", t.SetBy is null ? null : $"{t.Label}, set by {t.SetBy}, {Date(t.SetAt!.Value)}", t.Note);
        // With a server, its administrators choose the signers on the web page.
        var choose = _main.State.HasServer || t.Signer is null ? null
            : t.Signature == SignatureMarks.Unknown ? Ui.Button("Trust this signer", async () =>
            {
                if (!await Dialogs.Form(this, "Trust this signer?", Text($"{t.SignatureText} Everything that was signed with this certificate, now and later, will be Vendor Signed. Only do this if you know that the certificate belongs to the vendor. Its fingerprint is {t.Signer}.", wrap: true), "Trust", () => { })) return;
                Repo.TrustSigner(t.Signer, _main.State.Author); Refresh();
            }, null, "plain")
            : t.Signature == SignatureMarks.Trusted ? Ui.Button("Stop trusting this signer", () => { Repo.DistrustSigner(t.Signer, _main.State.Author); Refresh(); }, null, "plain") : null;
        var bus = FitsTag("Bus revision", t.Bus); var firmware = FitsTag("Firmware", t.Firmware);
        return Col(3, said.Length == 0 ? null : Text(said, "muted small", true),
            t.Signature is null ? null : Text(t.SignatureText + (t.Signature == SignatureMarks.Unknown ? " Nobody has confirmed yet that this signer is the vendor." : ""), "muted small", true), choose,
            bus is null && firmware is null ? Text("Compatibility not stated", "muted small") : Wrap(bus, firmware));
    }

    private static Grid Properties(Revision r)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,14,*"), RowSpacing = 4 };
        foreach (var (name, value) in r.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new(GridLength.Auto));
            var (a, b) = (Text(name, "muted small"), Text(value, "small", true));
            a.VerticalAlignment = VerticalAlignment.Top; Grid.SetRow(a, row); Grid.SetRow(b, row); Grid.SetColumn(b, 2);
            grid.Children.Add(a); grid.Children.Add(b);
        }
        return grid;
    }

    /// <summary>Only a server keeps single files in a recycle bin.</summary>
    private string InBin => _main.State.HasServer ? " You can restore it from the recycle bin." : "";

    private Control PicturePanel(List<Attachment> pictures, Revision? current)
    {
        var wrap = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var p in pictures)
        {
            var remove = Ui.Button(null, () => { Repo.DeleteAttachment(p.Id, _main.State.Author); Refresh(); }, "close", "", "Remove this picture"); remove.MinHeight = 24; remove.HorizontalAlignment = HorizontalAlignment.Right; remove.VerticalAlignment = VerticalAlignment.Top;
            // Linked pictures are opened in the browser. The app itself does not contact other servers.
            Control image = p.Sha256 is not null ? Picture(_main.Pictures, p.Sha256, 112) : Linked(p);
            ToolTip.SetTip(image, p.Caption ?? p.FileName);
            wrap.Children.Add(new Panel { Children = { image, remove } });
        }
        var hint = pictures.Count > 0 ? null : Text("Drop a picture here." + (current is { ImageNames.Count: > 0 } ? $" The file refers to {string.Join(", ", current.ImageNames)}." : ""), "muted small", true);
        async Task Take(List<InputFile> files) { foreach (var f in files) Repo.AddPicture(_id, f.Name, f.Data, null, _main.State.Author); Refresh(); await Task.CompletedTask; }
        return AcceptFiles(Panel(Head(Text("Pictures", "h2"), Ui.Button(null, async () => await Take(await OpenFiles(this, "Pictures", true, "*.bmp", "*.dib", "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.ico")), "image", "plain", "Add a picture"), Ui.Button(null, LinkPicture, "link", "plain", "Link a picture on the web")),
            pictures.Count > 0 ? wrap : hint!, 14), Take);

        Control Linked(Attachment p)
        {
            var b = new Button { Width = 112, Height = 112, Content = Text(p.Caption ?? Repository.WebLink(p.Url)?.Host ?? "Link", "small", true), HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Click += async (_, _) => await MainWindow.OpenLink(this, p.Url!);
            return b;
        }
    }

    private async Task LinkPicture()
    {
        TextBox url = Input(hint: "https://"), caption = Input();
        if (await Dialogs.Form(this, "Link a picture", Col(12, Field("Web address", url), Field("Caption", caption)), "Link", () => Repo.LinkPicture(_id, url.Text ?? "", caption.Text, _main.State.Author))) Refresh();
    }

    /// <summary>Says so if a file is only on the server.</summary>
    private Border? Here(string sha) { if (Repo.Blobs.Exists(sha)) return null; var tag = Tag("On the server"); ToolTip.SetTip(tag, "Not on this computer. It is fetched when you open it."); return tag; }

    private Button OfflineButton()
    {
        var kept = Repo.GetOffline(_id) is not null;
        var button = Ui.Button(kept ? "Kept offline" : "Keep offline", () => Dialogs.KeepOffline(_main, [_id], "this device"), "offline", tip: kept ? "The files of this device are kept on this computer" : "Keep the files of this device on this computer");
        if (kept) { button[!BackgroundProperty] = Resource("Tint"); button[!ForegroundProperty] = Resource("TintText"); }
        return button;
    }

    /// <summary>Rows for documents or links, or the hint if there are none. A link is a document with an address in place of a file.</summary>
    private StackPanel Rows(List<Attachment> documents, string none)
    {
        var rows = new StackPanel();
        foreach (var a in documents)
        {
            var name = Ui.Button(a.Caption ?? a.Url ?? a.FileName, () => _main.OpenDocument(a), null, "link"); name.HorizontalAlignment = HorizontalAlignment.Left;
            ((TextBlock)name.Content!).TextWrapping = TextWrapping.Wrap;
            var facts = Wrap(Text(a.Url is null ? Join("  ·  ", a.Caption is null ? null : a.FileName, Size(a.Size)) : "Link to " + new Uri(a.Url).Host, "muted small", true), a.Sha256 is null ? null : Here(a.Sha256));
            var remove = Ui.Button(null, async () =>
            {
                if (!await Dialogs.Confirm(this, a.Url is null ? "Remove this document?" : "Remove this link?", $"{a.Caption ?? a.Url ?? a.FileName} will leave this device here{(_main.State.HasServer ? " and, after a sync, everywhere else" : "")}.{InBin}", "Remove")) return;
                Repo.DeleteAttachment(a.Id, _main.State.Author); Refresh();
            }, "close", "plain", "Remove " + (a.Caption ?? a.Url ?? a.FileName));
            // The buttons stay at the right even though the column is narrow.
            var line = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Lead(Icon(a.Url is null ? "document" : "link"), Col(1, name, facts)), Row(0, a.Sha256 is null ? null : Ui.Button(null, () => Dialogs.SaveAttachment(_main, a), "export", "plain", "Save " + a.FileName), remove) } };
            Grid.SetColumn(line.Children[1], 1);
            var row = new Border { Padding = new Thickness(14, 6, 6, 6), BorderThickness = new Thickness(0, 0, 0, 1), Child = line };
            row[!Border.BorderBrushProperty] = Resource("Line");
            rows.Children.Add(row);
        }
        if (documents.Count == 0) { var hint = Text(none, "muted small", true); hint.Margin = new Thickness(14, 12); rows.Children.Add(hint); }
        return rows;
    }

    private Control DocumentPanel(List<Attachment> documents)
    {
        async Task Take(List<InputFile> files)
        {
            if (files.Count == 1)
            {
                var title = Input();
                if (!await Dialogs.Form(this, "Add a document", Col(12, Text(files[0].Name, "mono", true), Field("Title, for example \"User manual, English\"", title)), "Add", () => Repo.AddDocument(_id, files[0].Name, files[0].Data, title.Text, _main.State.Author))) return;
            }
            else foreach (var f in files) Repo.AddDocument(_id, f.Name, f.Data, null, _main.State.Author);
            Refresh();
        }
        return AcceptFiles(Panel(Head(Text("Manuals and documents", "h2"), Ui.Button(null, async () => await Take(await OpenFiles(this, "Documents", true)), "add", "plain", "Add a document")), Rows(documents, "Drop a manual or another supporting file here.")), Take);
    }

    private Border LinkPanel(List<Attachment> links) => Panel(Head(Text("Links", "h2"), Ui.Button(null, AddLink, "add", "plain", "Add a link")), Rows(links, "Add the vendor's page, a manual on the web or a download."));

    private async Task AddLink()
    {
        TextBox url = Input(hint: "https://"), title = Input();
        if (await Dialogs.Form(this, "Add a link", Col(12, Field("Web address", url), Field("Title, for example \"Vendor page\" or \"User manual, English\"", title)), "Add", () => Repo.LinkDocument(_id, url.Text ?? "", title.Text, _main.State.Author))) Refresh();
    }

    private Border NotesPanel(Device d) => Panel(Head(Text("Notes", "h2"), Ui.Button(d.Notes is null ? "Write notes" : "Edit notes", () => EditNotes(d), "edit")),
        d.Notes is null ? Text("No notes yet.", "muted small") : MarkdownView.Build(DeviceNotes.Read(d.Notes), 0), 14);

    private async Task EditNotes(Device d)
    {
        if (await Dialogs.EditNotes(this, d.Notes, text => Repo.UpdateDevice(_id, new DeviceChanges { Notes = text, NotesFrom = d.Notes ?? "" }, _main.State.Author))) Refresh();
    }

    private async Task EditDetails(Device d)
    {
        TextBox vendor = Input(d.Vendor), model = Input(d.Model), ident = Input(d.Ident), network = Input(d.Network), category = Input(d.Category);
        var body = Col(12, Text("These details describe the entry in the library. The device file itself does not change.", "muted small", true), Field("Vendor", vendor), Field("Model", model), Field("Ident number", ident), Field("Network", network), Field("Device type", category));
        if (await Dialogs.Form(this, "Edit details", body, "Save", () => Repo.UpdateDevice(_id, new DeviceChanges { Vendor = vendor.Text ?? "", Model = model.Text ?? "", Ident = ident.Text ?? "", Network = network.Text ?? "", Category = category.Text ?? "" }, _main.State.Author))) Refresh();
    }

    private async Task AddRevision(RevisionLine l)
    {
        if (await OpenFiles(this, "Add a revision", false) is not [var file]) return;
        var notes = Input(lines: 3);
        var ours = new CheckBox { Content = "This file was changed by us, not released by the vendor" };
        var (number, major) = CommunityChoice(l, null);
        number?.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(CheckBox.IsChecked)) { Source = ours });
        if (await Dialogs.Form(this, "Add a revision", Col(12, Text(file.Name, "mono"), Field("What changed?", notes), ours, number), "Add", () =>
        {
            if (string.IsNullOrWhiteSpace(notes.Text)) throw new DeviceRepoException("Say what changed in the revision notes.");
            var result = Repo.Import([file], new ImportOptions { DeviceId = _id, Variant = l.Variant, Notes = notes.Text, Modified = ours.IsChecked == true, Major = major(), Author = _main.State.Author })[0];
            if (result.Status is ImportStatus.Failed or ImportStatus.Duplicate) throw new DeviceRepoException(result.Message!);
        })) Refresh();
    }
}
