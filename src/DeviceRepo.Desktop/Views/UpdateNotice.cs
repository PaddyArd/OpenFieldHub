using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DeviceRepo.Core;
using DeviceRepo.Desktop.Services;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>Says above every page that the server has a newer app, and fetches it. Stays until the app is updated, or put off if that is possible.</summary>
internal sealed class UpdateNotice : UserControl
{
    private readonly MainWindow _main;
    private AppUpdate? _shown;
    private bool _later;
    /// <summary>The version that was downloaded, and where to.</summary>
    private (string Version, string Folder)? _saved;

    public UpdateNotice(MainWindow main) { _main = main; IsVisible = false; }

    public void Show(AppUpdate? update)
    {
        // The state changes often during a sync, so only draw again if this did.
        if (update == _shown || (update is not null && _shown is not null && update.Version == _shown.Version && update.Required == _shown.Required && update.Problem == _shown.Problem && update.Files.SequenceEqual(_shown.Files))) return;
        if (update?.Version != _shown?.Version) _later = false;
        _shown = update;
        Draw();
    }

    private void Draw()
    {
        var update = _shown;
        IsVisible = update is not null && (update.Required || !_later && _main.State.Settings.SkippedVersion != update.Version && (update.Files.Count > 0 || update.Problem is not null));
        if (!IsVisible) { Content = null; return; }

        var text = update!.Required ? $"The server now runs version {update.Version}, and this app ({AppUpdate.OwnVersion}) is too old to sync with it. You can keep working, and your changes are sent after the update."
            : $"Version {update.Version} of this app is available. You have {AppUpdate.OwnVersion}.";
        var saved = _saved is { } s && s.Version == update.Version ? s.Folder : null;
        if (saved is not null) text = $"Version {update.Version} was saved in {saved}. {AppUpdate.NextStep(update.Files)}";
        else if (update.Files.Count == 0) text += " " + (update.Problem ?? "The server has no installer to offer, so ask your administrator for it.");

        var status = Text(text, wrap: true);
        var download = update.Files.Count == 0 || saved is not null ? null : Ui.Button("Download", async () =>
        {
            var folder = (await _main.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads))?.TryGetLocalPath() ?? await PickFolder(this, "Folder for the download");
            if (folder is null) return;
            try { await _main.State.DownloadUpdateAsync(update, folder, new Progress<string>(p => status.Text = p)); }
            finally { status.Text = text; }
            _saved = (update.Version, folder);
            Draw();
        }, "export", "primary");
        var open = saved is null ? null : Ui.Button("Open folder", async () => { if (!await _main.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(saved))) throw new DeviceRepoException("The folder could not be opened."); }, null, "primary");
        var later = update.Required ? null : Ui.Button("Later", () => { _later = true; Draw(); }, null, "plain", "Ask again when the app starts the next time");
        var skip = update.Required ? null : Ui.Button("Skip this version", () => { _main.State.Save(_main.State.Settings with { SkippedVersion = update.Version }); Draw(); }, null, "plain");
        var note = Note(update.Required ? "warning" : "info", Head(status, skip, later, open, download));
        note.Margin = new Thickness(12, 10, 12, 2);
        Content = note;
    }
}
