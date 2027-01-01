using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeviceRepo.Core;
using DeviceRepo.Core.Reading;
using DeviceRepo.Core.Storage;
using DeviceRepo.Desktop.Services;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

public sealed class MainWindow : Window
{
    private readonly ContentControl _content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel _toasts = new() { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18), MaxWidth = 420 };
    private readonly Dictionary<string, Button> _nav = [];
    private readonly List<TextBlock> _labels = [];
    private readonly Border _side;
    private readonly ContentControl _brand;
    private readonly LayoutTransformControl _scaled = new();
    /// <summary>In a small window the menu opens only for now, and the choice for larger ones stays as it was.</summary>
    private bool _openSmall;
    private bool Small => Width < 960;
    private readonly TextBlock _syncText = Text("", "small muted");
    private readonly Button _syncButton;
    /// <summary>Earlier places, for the Back button. Each one builds its view again, so it is never out of date.</summary>
    private readonly Stack<(string Section, Func<Control> View)> _history = [];
    private (string Section, Func<Control> View) _here;
    private BrowseView? _browse;
    private bool _closed;
    private readonly UpdateNotice _update;
    private readonly RequestNotice _requests;

    internal AppState State { get; }
    internal AppPictures Pictures { get; }

    public MainWindow(AppState state)
    {
        State = state;
        Pictures = new AppPictures(state);
        Title = "OpenFieldHub";
        (Width, Height, MinWidth, MinHeight) = (1280, 800, 640, 440);
        // A small or strongly scaled screen can have less room than that.
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is not { } screen) return;
            var room = screen.WorkingArea.Size.ToSize(screen.Scaling);
            if (Width > room.Width || Height > room.Height - 32) WindowState = WindowState.Maximized;
        };
        using (var icon = AssetLoader.Open(new Uri("avares://OpenFieldHub/Assets/icon.png"))) Icon = new WindowIcon(icon);

        var menu = new DockPanel { Margin = new Thickness(6, 8) };
        var bottom = Col(2, Nav("settings", "Settings", "settings", () => new SettingsView(this)), Item("Collapse", "menu", ToggleMenu));
        DockPanel.SetDock(bottom, Dock.Bottom);
        menu.Children.Add(bottom);
        _brand = new ContentControl { Margin = new Thickness(6, 4, 0, 14), HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(_brand, Dock.Top);
        menu.Children.Add(_brand);
        menu.Children.Add(Col(2, Nav("browse", "Library", "browse", () => _browse ??= new BrowseView(this)), Nav("projects", "Projects", "project", () => new ProjectsView(this)), Nav("basket", "Basket", "basket", () => new BasketView(this)), Nav("add", "Add files", "add", () => new AddView(this)),
            Nav("compare", "Compare", "compare", () => new CompareView(this)), Nav("catalogues", "Catalogues", "catalogue", () => new CataloguesView(this)), Nav("link", "PROFIBUS link", "link", () => new LinkView(this)), Nav("recycled", "Recycle bin", "trash", () => new RecycleView(this))));
        _side = new Border { Child = menu, BorderThickness = new Thickness(0, 0, 1, 0) };
        _side[!Border.BackgroundProperty] = Resource("Nav"); _side[!Border.BorderBrushProperty] = Resource("Line");

        _syncButton = Ui.Button("Sync now", async () =>
        {
            if (State.State is SyncState.NotConnected or SyncState.SignInNeeded or SyncState.CertificateProblem) { Open("settings"); return; }
            if (await State.SyncAsync() is { } r) Toast(r.Sent + r.Received + r.FilesReceived == 0 ? "Everything is up to date." : $"Sent {Plural(r.Sent, "change")} and received {r.Received}.");
        }, "sync", "plain");
        var status = new Border { Padding = new Thickness(14, 1, 6, 1), BorderThickness = new Thickness(0, 1, 0, 0), Child = Head(_syncText, _syncButton) };
        status[!Border.BackgroundProperty] = Resource("Nav"); status[!Border.BorderBrushProperty] = Resource("Line");

        _update = new UpdateNotice(this);
        _requests = new RequestNotice(this);
        DockPanel.SetDock(_update, Dock.Top); DockPanel.SetDock(_requests, Dock.Top);
        DockPanel.SetDock(_side, Dock.Left); DockPanel.SetDock(status, Dock.Bottom);
        _scaled.Child = new DockPanel { Children = { status, _side, _update, _requests, new Panel { Children = { _content, _toasts } } } };
        Content = _scaled;
        ApplyMenu(); Scale(Width);
        SizeChanged += (_, e) => { if (!Small) _openSmall = false; ApplyMenu(); Scale(e.NewSize.Width); };

        Closed += (_, _) => _closed = true;
        State.StateChanged += () => WhileOpen(ShowState);
        State.LibraryUpdated += () => WhileOpen(() =>
        {
            foreach (var warning in State.Warnings) Toast(warning, true);
            // Not while someone types: their text would be lost.
            if (_content.Content is IRefreshable view) view.Refresh();
        });
        State.MirrorUpdated += problems => WhileOpen(() =>
        {
            if (problems.Count > 0) Toast(problems.Count == 1 ? "Mirror: " + problems[0] : $"Mirror: {problems.Count:N0} files or folders need a look. Settings lists them.", true);
        });
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && _content.Content is BrowseView b) { b.FocusSearch(); e.Handled = true; }
            else if (e.Key == Key.F5) { (_content.Content as IRefreshable)?.Refresh(); e.Handled = true; }
            else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) { GoBack(); e.Handled = true; }
        });
        ShowState();
        Open("browse");
        Opened += (_, _) => State.StartAutoSync();
    }

    /// <summary>For news from other threads. A sync can outlast the window, and then the library may be gone as well.</summary>
    private void WhileOpen(Action action) => Dispatcher.UIThread.Post(() => { if (!_closed) action(); });

    internal static MainWindow? Of(Visual from) => TopLevel.GetTopLevel(from) switch { MainWindow m => m, Window { Owner: MainWindow m } => m, _ => null };

    // ---------------------------------------------------------------- moving around

    internal void Open(string section) => ((Action)_nav[section].Tag!)();
    internal void Show(string section, Func<Control> view)
    {
        if (_here.View is not null) _history.Push(_here);
        Go(section, view);
    }
    internal void Replace(string section, Func<Control> view) => Go(section, view);
    internal void GoBack() { if (_history.TryPop(out var last)) Go(last.Section, last.View); }
    /// <summary>Opens the text of a file, which may have to come from the server first.</summary>
    internal async Task ShowFile(string revisionId, bool edit)
    {
        await State.FetchAsync([State.Repository.GetRevision(revisionId).Sha256]);
        Show("browse", () => new FileView(this, revisionId, edit));
    }

    /// <summary>Opens a web page. Other kinds of address could start a program, and links come from other people.</summary>
    internal static async Task OpenLink(Visual from, string url)
    {
        if (Repository.WebLink(url) is not { } address) { Of(from)?.Toast("This link is not a web address, so it was not opened.", true); return; }
        await GetTopLevel(from)!.Launcher.LaunchUriAsync(address);
    }

    /// <summary>Opens a document in the built-in reader, or in the program of the system if that was chosen.</summary>
    internal async Task OpenDocument(Attachment a)
    {
        if (a.Url is not null) { await OpenLink(this, a.Url); return; }
        await State.FetchAsync([a.Sha256!]);
        if (PdfDocument.IsInstalled && !State.Settings.SystemReaders && Reader.For(a.FileName, State.Repository.Blobs.Read(a.Sha256!)) != ReaderKind.None)
            Show("browse", () => new ReaderView(this, a.Id));
        else await OpenWithSystem(a);
    }

    internal async Task OpenWithSystem(Attachment a)
    {
        if (!Reader.IsSafeToOpen(a.FileName)) { Toast("This type of file is only saved, not opened, because it could contain a program."); await Dialogs.SaveAttachment(this, a); return; }
        var file = State.CopyToOpen(a);
        if (!await Launcher.LaunchFileInfoAsync(new FileInfo(file))) throw new DeviceRepoException("The system has no program for this type of file. Save it instead.");
    }

    internal void RefreshView() => (_content.Content as IRefreshable)?.Refresh();
    internal void ShowDevice(string id) => Show("browse", () => new DeviceView(this, id));
    internal void ShowProject(string id) => Show("projects", () => new ProjectView(this, id));
    internal void ShowCompare(string left, string right) => Show("compare", () => new CompareView(this, left, right));

    private void Go(string section, Func<Control> view)
    {
        foreach (var (name, button) in _nav) button.Classes.Set("on", name == section);
        try
        {
            _content.Content = view();
            _here = (section, view);
            if (_content.Content is BrowseView b) b.Refresh();
        }
        catch (DeviceRepoException ex) { Toast(ex.Message, true); if (_history.Count > 0) GoBack(); }
    }

    private Button Nav(string section, string label, string icon, Func<Control> view)
    {
        void Click() { _history.Clear(); _here = default; Go(section, view); }
        var button = Item(label, icon, Click);
        button.Tag = (Action)Click;
        _nav[section] = button;
        return button;
    }

    private Button Item(string label, string icon, Action click)
    {
        var text = Text(label);
        _labels.Add(text);
        var button = new Button { Classes = { "nav" }, Content = Row(9, new Border { Classes = { "mark" }, VerticalAlignment = VerticalAlignment.Stretch }, Icon(icon, 19), text) };
        ((StackPanel)button.Content).Children[0].VerticalAlignment = VerticalAlignment.Stretch;
        ((StackPanel)button.Content).Height = 36;
        ToolTip.SetTip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private void ToggleMenu()
    {
        if (Small) _openSmall = !_openSmall; else State.Save(State.Settings with { SlimMenu = !State.Settings.SlimMenu });
        ApplyMenu();
    }
    private void ApplyMenu()
    {
        var slim = Small ? !_openSmall : State.Settings.SlimMenu;
        var width = slim ? 50 : 204;
        if (_side.Width == width) return;
        _side.Width = width;
        _brand.Content = slim ? Logo.Mark(26) : Logo.Full(164);
        foreach (var label in _labels) label.IsVisible = !slim;
    }

    /// <summary>
    /// The system already enlarges everything by the scale that is set for the screen. A window that is still very wide after
    /// that, such as on a large 4K monitor at 100%, gets larger text as well, in the same steps as the web page.
    /// </summary>
    private void Scale(double width)
    {
        var scale = width >= 3000 ? 1.28 : width >= 2200 ? 1.1 : 1;
        if ((_scaled.LayoutTransform as ScaleTransform)?.ScaleX != scale) _scaled.LayoutTransform = new ScaleTransform(scale, scale);
    }

    // ---------------------------------------------------------------- messages

    private void ShowState()
    {
        var collected = State.Settings.Basket.Count;
        ((TextBlock)((StackPanel)_nav["basket"].Content!).Children[2]).Text = collected == 0 ? "Basket" : $"Basket ({collected:N0})";
        ToolTip.SetTip(_nav["basket"], collected == 0 ? "Export basket" : $"Export basket, {Plural(collected, "device")}");
        var unsent = State.Unsent > 0 ? $" {Plural(State.Unsent, "change")} not sent yet." : "";
        var last = State.LastSync is { } t ? $"Last sync {Date(t)}." : "";
        _syncText.Text = State.State switch
        {
            SyncState.NotConnected => "Local library, not connected to a server.",
            SyncState.SignInNeeded => $"Sign in to the server again to sync.{unsent}",
            SyncState.UpdateNeeded => $"Sync waits until this app is updated.{unsent}",
            SyncState.CertificateProblem => $"Not syncing. {State.StateText}{unsent}",
            SyncState.Running => State.StateText ?? "Syncing",
            SyncState.Offline => $"Working offline. {State.StateText}{unsent}",
            _ => $"{new Uri(State.Settings.Server!).Authority}, {State.Settings.UserName}. {last}{unsent}",
        };
        ((TextBlock)((StackPanel)_syncButton.Content!).Children[1]).Text = State.State switch { SyncState.NotConnected => "Connect to a server", SyncState.SignInNeeded => "Sign in", SyncState.CertificateProblem => "Check certificate", _ => "Sync now" };
        _syncButton.IsEnabled = State.State != SyncState.Running;
        _update.Show(State.Update);
        _requests.Show();
    }

    internal void Toast(string text, bool error = false)
    {
        var note = Note(error ? "error" : "info", text);
        note.BoxShadow = Avalonia.Media.BoxShadows.Parse("0 6 20 0 #60000000");
        _toasts.Children.Add(note);
        while (_toasts.Children.Count > 5) _toasts.Children.RemoveAt(0);
        DispatcherTimer.RunOnce(() => _toasts.Children.Remove(note), TimeSpan.FromSeconds(error ? 9 : 4));
    }
}

/// <summary>A view that can load its data again without losing anything the user typed.</summary>
internal interface IRefreshable { void Refresh(); }
