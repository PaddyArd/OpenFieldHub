using Avalonia;
using Avalonia.Controls;
using DeviceRepo.Core;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>What was deleted. With a server this is the server's list, because it knows who deleted what. Without one, it is the devices deleted here.</summary>
internal sealed class RecycleView : UserControl, IRefreshable
{
    private readonly MainWindow _main;
    private int _turn;

    public RecycleView(MainWindow main) { _main = main; Load(true); }

    /// <summary>Also called after a sync, so it must not start one itself.</summary>
    public void Refresh() => Load(false);

    private async void Load(bool sendFirst)
    {
        var turn = ++_turn;
        var state = _main.State;
        if (!state.HasServer)
        {
            var devices = state.Repository.Search(new DeviceQuery { DeletedOnly = true, Sort = "updated", Limit = 1000 }).Items;
            Show("Devices that were deleted on this computer. They stay here until you restore them.",
                [.. devices.Select(d => Line(Name(d), Join("  ·  ", "Device", d.Vendor, "deleted " + Date(d.UpdatedAt)), () => { state.Repository.SetDeviceDeleted(d.Id, false, state.Author); return Task.CompletedTask; }))]);
            return;
        }
        if (Content is null) Show("Asking the server", null);
        try
        {
            var bin = await state.GetRecycledAsync(sendFirst);
            if (turn != _turn) return;
            if (bin is null) { Show("The server is too old to have a recycle bin. Ask its administrator to update it.", null); return; }
            var whose = state.Settings.IsAdmin ? "Everything that was deleted, by anyone." : "What you deleted. An administrator can also restore what others deleted.";
            Show($"{whose} After {Plural(bin.Days, "day")} it is removed for good.", [.. bin.Items.Select(i => Line(i.Name,
                Join("  ·  ", Kind(i.Kind), i.Kind == RecycleKinds.Device ? null : i.Device, $"deleted {Date(i.DeletedAt)}{(state.Settings.IsAdmin && i.DeletedBy is not null ? " by " + i.DeletedBy : "")}", $"until {Date(i.Until)}"), () => state.RestoreAsync(i.Id)))]);
        }
        catch (DeviceRepoException ex) { if (turn == _turn) Show("The recycle bin is on the server. " + ex.Message, null); }
    }

    private void Show(string about, List<Control>? lines) =>
        Content = Page(Text("Recycle bin", "h1"), Text(about, "muted", true), lines is null ? null : Panel(null, lines.Count == 0 ? Empty("The recycle bin is empty.") : Col(0, [.. lines])));

    private Border Line(string name, string facts, Func<Task> restore)
    {
        var button = Ui.Button("Restore", async () => { await restore(); _main.Toast($"{name} was restored."); Refresh(); });
        var row = new Border { Padding = new Thickness(14, 8, 10, 8), BorderThickness = new Thickness(0, 0, 0, 1), Child = Head(Col(2, Text(name, wrap: true), Text(facts, "muted small", true)), button) };
        row[!Border.BorderBrushProperty] = Resource("Line");
        return row;
    }

    private static string Kind(string kind) => kind switch { RecycleKinds.Device => "Device", RecycleKinds.Revision => "Revision", RecycleKinds.Picture => "Picture", RecycleKinds.Project => "Project", RecycleKinds.Version => "Project version", _ => "Manual or document" };
}
