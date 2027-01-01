using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using DeviceRepo.Core.Storage;
using static DeviceRepo.Desktop.Views.Ui;

namespace DeviceRepo.Desktop.Views;

/// <summary>Shows the text of a device file, or edits it into a new revision.</summary>
internal sealed class FileView : UserControl
{
    public FileView(MainWindow main, string revisionId, bool edit)
    {
        var repo = main.State.Repository;
        var r = repo.GetRevision(revisionId);
        var detail = repo.GetDevice(r.DeviceId);
        var line = detail.Lines.First(l => l.Revisions.Any(x => x.Id == r.Id));
        var text = repo.GetText(r).Text;
        var editor = new TextEditor { Document = new TextDocument(text), IsReadOnly = !edit, ShowLineNumbers = true, FontSize = 13, Padding = new Thickness(6), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        editor[!FontFamilyProperty] = Resource("Mono"); editor[!BackgroundProperty] = Resource("Input"); editor[!ForegroundProperty] = Resource("Text"); editor[!TextEditor.LineNumbersForegroundProperty] = Resource("Muted");
        editor.TextArea.TextView.LineTransformers.Add(new Highlighter(editor, text.TrimStart().StartsWith('<')));
        editor.Options.EnableHyperlinks = editor.Options.EnableEmailHyperlinks = false;
        Avalonia.Automation.AutomationProperties.SetName(editor, "File contents");
        var search = SearchPanel.Install(editor);

        var notes = Input(hint: "What did you change?");
        // The latest edits of the same version, if this is another one. In a conflict, none of them comes after the others.
        var latest = line.Conflict || line.EndIds.Contains(r.Id) ? [] : line.Revisions.Where(x => x.SourceVersion == r.SourceVersion && line.EndIds.Contains(x.Id)).ToList();
        var (number, major) = CommunityChoice(line, r.SourceVersion);
        async Task Leave() { if (!edit || !editor.IsModified || await Dialogs.Confirm(this, "Leave without saving?", "Your changes to this file will be lost.", "Leave")) main.GoBack(); }
        var title = Lead(Ui.Button(null, Leave, "back", "plain", "Back"), Col(0, Text(r.FileName, "mono"), Text($"{Name(detail.Device)}, {Date(r.CreatedAt)}", "muted small")));
        Control head = edit
            ? Head(title, Ui.Button("Cancel", Leave), Ui.Button("Save as new revision", () =>
            {
                var saved = repo.SaveText(r.Id, editor.Text, notes.Text, main.State.Author, major(), [.. latest.Select(x => x.Id)]);
                main.Toast(saved.Warning is not null && saved.Warning != r.Warning ? "Saved, but check the file. " + saved.Warning : $"Saved as community v{saved.CommunityVersion} from {saved.CommunityBase}.", saved.Warning is not null && saved.Warning != r.Warning);
                main.GoBack();
            }, null, "primary"))
            : Head(title, Ui.Button("Find", () => { search.Open(); search.Focus(); }, "search", tip: "Ctrl+F"), Ui.Button("Save as", () => Dialogs.SaveRevision(main, r), "export"), Ui.Button("Edit", () => main.Replace("browse", () => new FileView(main, revisionId, true)), "edit"));
        var top = Col(10, head, edit && latest.Count > 0 ? Note("warning", $"{Community(latest[0])} is the latest variant of this version. What you save comes after it, but has its changes only if this file has them.") : null, edit ? Field("What did you change?", notes) : null, edit ? number : null);
        top.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(top, Dock.Top);
        var frame = new Border { Classes = { "panel" }, Child = editor, ClipToBounds = true };
        Content = new DockPanel { Margin = new Thickness(20, 14, 20, 16), Children = { top, frame } };
        if (edit) AttachedToVisualTree += (_, _) => editor.TextArea.Focus();
    }

    /// <summary>Comments, keywords and strings, in the colours of the theme.</summary>
    private sealed class Highlighter(TextEditor editor, bool xml) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var text = CurrentContext.Document.GetText(line);
            if (text.Length > 4000) return;
            int i = 0;
            if (!xml)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                var start = i;
                if (i < text.Length && text[i] == '[') { i = text.IndexOf(']', i) is >= 0 and var end ? end + 1 : text.Length; }
                else while (i < text.Length && (char.IsLetterOrDigit(text[i]) || "_.#()".Contains(text[i]))) i++;
                Paint(start, i, "Accent");
            }
            for (var quote = -1; i <= text.Length; i++)
            {
                if (i == text.Length) { if (quote >= 0) Paint(quote, i, "Ok"); break; }
                if (text[i] == '"') { if (quote < 0) quote = i; else { Paint(quote, i + 1, "Ok"); quote = -1; } }
                else if (quote >= 0) continue;
                else if (!xml && (text[i] == ';' || text[i] == '$')) { Paint(i, text.Length, "Muted"); break; }
                else if (xml && text[i] == '<')
                {
                    if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0) { var end = text.IndexOf("-->", i, StringComparison.Ordinal); end = end < 0 ? text.Length : end + 3; Paint(i, end, "Muted"); i = end - 1; continue; }
                    var stop = i + 1;
                    while (stop < text.Length && (char.IsLetterOrDigit(text[stop]) || "/?_:.-".Contains(text[stop]))) stop++;
                    Paint(i, stop, "Accent"); i = stop - 1;
                }
            }
            void Paint(int from, int to, string key)
            {
                if (to > from && editor.TryFindResource(key, editor.ActualThemeVariant, out var brush)) ChangeLinePart(line.Offset + from, line.Offset + to, e => e.TextRunProperties.SetForegroundBrush((IBrush)brush!));
            }
        }
    }
}
