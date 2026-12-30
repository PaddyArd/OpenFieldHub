using Avalonia;
using Avalonia.Controls;
using DeviceRepo.Core.Storage;
using DeviceRepo.Desktop.Services;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>The forms for where a file comes from and what it fits.</summary>
internal static class TrustDialogs
{
    public static Task<bool> Set(Visual from, AppState state, string current, string? note, bool devices, Action<string, string?> save)
    {
        var choices = new[] { TrustStates.Verified, TrustStates.Vendor, TrustStates.Draft, TrustStates.Unverified }.Where(s => s != TrustStates.Verified || state.MayVerify).Select(s => (s, TrustStates.Label(s))).ToList();
        var tip = Text("", "muted small", true);
        var start = choices.Any(c => c.s == current) ? current : TrustStates.Unverified;
        void Explain(string s) => tip.Text = TrustTip(s) + ".";
        var choice = Choice(choices, start, Explain);
        Explain(start);
        var text = Input(note);
        text.MaxLength = Mark.MostInText;
        return Dialogs.Form(from, "Where does this come from?", Col(12, Field("Source", choice), tip, Field("Note, for example the web address or what was checked", text),
            devices ? Text("This is about the current files of the devices. Earlier revisions stay as they are.", "muted small", true) : null,
            Text("It counts for exactly these contents. An edited file starts again as a Community Draft." + (state.MayVerify ? "" : " Only administrators can set Internal Verified."), "muted small", true)), "Save", () => save((string)Chosen(choice)!, text.Text));
    }

    public static Task<bool> Fits(Visual from, Revision r, FileTrust t, Action<CompatibilityChanges> save)
    {
        TextBox bus = Input(t.Bus.Typed), firmware = Input(t.Firmware.Typed);
        bus.MaxLength = firmware.MaxLength = Mark.MostInText;
        return Dialogs.Form(from, "What does this file fit?", Col(12, Text(r.FileName, "mono", true), Text("What the file says itself is shown beside this. What you enter is marked as typed in.", "muted small", true),
            Field("Bus revision" + (t.Bus.Stated is null ? ", for example PROFINET V2.4" : ", the file says " + t.Bus.Stated), bus), Field("Firmware" + (t.Firmware.Stated is null ? ", for example V2.1 to V3.4" : ", the file says " + t.Firmware.Stated), firmware)), "Save",
            () => save(new CompatibilityChanges(bus.Text ?? "", firmware.Text ?? "")));
    }
}
