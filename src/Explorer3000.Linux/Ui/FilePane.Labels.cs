using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Etykiety i komentarze (3.0, B3.4): te same atrybuty plików co w Dolphinie (<see cref="FileLabels"/>). Widać je przy
/// nazwie, szuka się po nich (<c>etykieta:</c>) i zmienia w oknie z menu. Tylko pliki na dyskach tego komputera.
/// </summary>
public sealed partial class FilePane
{
    CancellationTokenSource? _labelsCts;

    bool LabelsHere => FileLabels.Supported && !IsPlace && !IsRemote && !IsArchive && !Gvfs.Contains(State.CurrentPath);

    /// <summary>Etykiety elementu do filtra; odczyt raz na element (z serwera i z chmury przez gvfs nie czytamy).</summary>
    static IReadOnlyList<string> TagsOf(FileItem item)
    {
        if (item.Labels == null && !item.IsDrive && !RemotePath.IsRemote(item.FullPath) && !Gvfs.Contains(item.FullPath))
            item.Labels = FileLabels.Read(item.FullPath);
        return item.Labels?.Tags ?? Array.Empty<string>();
    }

    /// <summary>Czyta etykiety w tle i dopisuje do elementów listy. <paramref name="again"/>: także już przeczytane.</summary>
    async void RefreshLabels(IReadOnlyList<FileItem> items, bool again = true)
    {
        _labelsCts?.Cancel();
        var cts = _labelsCts = new CancellationTokenSource();
        if (!LabelsHere) return;
        var wanted = items.Where(i => !i.IsDrive && (again || i.Labels == null)).ToArray();
        if (wanted.Length == 0) return;
        try
        {
            var read = await Task.Run(() =>
            {
                var result = new List<(FileItem, LabelInfo)>(wanted.Length);
                foreach (var item in wanted)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    result.Add((item, FileLabels.Read(item.FullPath)));
                }
                return result;
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var (item, labels) in read) item.Labels = labels;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write(ex, State.CurrentPath); }
    }

    /// <summary>
    /// Przy nazwie: etykiety po przecinku i dymek, gdy jest komentarz (treść w podpowiedzi). W kolorze tekstu wiersza,
    /// nie w kolorze akcentu: na zaznaczonym wierszu byłyby niewidoczne.
    /// </summary>
    static Control LabelMark()
    {
        var icon = Look.Symbol(Look.Sym.Tag, 12);
        icon.Bind(Visual.IsVisibleProperty, new Binding(nameof(FileItem.Labels)) { Converter = HasTags });
        var tags = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 };
        tags.Bind(TextBlock.TextProperty, new Binding(nameof(FileItem.Labels)) { Converter = LabelText });
        tags.Bind(Visual.IsVisibleProperty, new Binding(nameof(FileItem.Labels)) { Converter = HasTags });
        var comment = Look.Symbol(Look.Sym.Comment, 13);
        comment.Bind(Visual.IsVisibleProperty, new Binding(nameof(FileItem.Labels)) { Converter = HasComment });
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(10, 0, 0, 0), Opacity = 0.75, Background = Brushes.Transparent,
            Children = { icon, tags, comment },
        };
        row.Bind(ToolTip.TipProperty, new Binding(nameof(FileItem.Labels)) { Converter = LabelTip });
        return row;
    }

    static readonly IValueConverter LabelText = new FuncValueConverter<LabelInfo?, string?>(l => l == null ? null : string.Join(", ", l.Tags));
    static readonly IValueConverter HasTags = new FuncValueConverter<LabelInfo?, bool>(l => l is { Tags.Count: > 0 });
    static readonly IValueConverter HasComment = new FuncValueConverter<LabelInfo?, bool>(l => l is { Comment.Length: > 0 });
    static readonly IValueConverter LabelTip = new FuncValueConverter<LabelInfo?, string?>(l =>
        l == null || l.IsEmpty ? null
        : string.Join("\n", new[]
        {
            l.Tags.Count > 0 ? L.T($"Etykiety: {string.Join(", ", l.Tags)}") : null,
            l.Comment.Length > 0 ? L.T($"Komentarz: {l.Comment}") : null,
        }.Where(x => x != null)));

    /// <summary>Etykiety użyte w tym folderze, do podpowiedzi w oknie i w menu filtrów.</summary>
    List<string> FolderTags() =>
        _folderItems.SelectMany(TagsOf).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).Take(30).ToList();

    /// <summary>Okno „Etykiety i komentarz”. Przy kilku elementach tylko etykiety: wspólne do edycji, własne zostają.</summary>
    async Task EditLabelsAsync()
    {
        var items = SelectedFileItems.Where(i => !i.IsDrive).ToList();
        if (items.Count == 0 || !FileLabels.Supported || IsRemote || IsArchive || TopLevel.GetTopLevel(this) is not Window owner) return;
        var before = await Task.Run(() => items.Select(i => FileLabels.Read(i.FullPath)).ToList());
        var common = FileLabels.Common(before.Select(b => b.Tags).ToList());
        bool one = items.Count == 1;

        var w = new DialogWindow(L.T("Etykiety i komentarz"), 520);
        var title = Look.Text(one ? PathUtil.Printable(items[0].Name) : L.T($"Zaznaczone elementy: {items.Count}"), 13, bold: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        w.Body.Children.Add(title);
        w.Body.Children.Add(Look.Text(one ? L.T("Etykiety (po przecinku)") : L.T("Etykiety wspólne dla zaznaczonych (po przecinku)"), 13));
        var tags = new TextBox { Text = string.Join(", ", common) };
        Avalonia.Automation.AutomationProperties.SetName(tags, L.T("Etykiety"));
        w.Body.Children.Add(tags);

        var known = FolderTags();
        if (known.Count > 0)
        {
            var chips = new WrapPanel();
            foreach (var tag in known)
            {
                var chip = Look.Button(tag, () =>
                {
                    var have = FileLabels.Split(tags.Text ?? "").ToList();
                    if (!have.Contains(tag)) have.Add(tag);
                    tags.Text = string.Join(", ", have);
                });
                chip.Margin = new Thickness(0, 0, 6, 6);
                chip.FontSize = 12;
                chips.Children.Add(chip);
            }
            w.Body.Children.Add(new ScrollViewer { Content = chips, MaxHeight = 96 });
        }

        TextBox? comment = null;
        if (one)
        {
            w.Body.Children.Add(Look.Text(L.T("Komentarz"), 13));
            comment = new TextBox { Text = before[0].Comment, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110 };
            Avalonia.Automation.AutomationProperties.SetName(comment, L.T("Komentarz"));
            w.Body.Children.Add(comment);
        }
        var note = Look.Text(L.T("Zapisane w samym pliku, tak jak w Dolphinie. Przechodzą przy kopiowaniu i przenoszeniu na dyskach, które je obsługują."), 12, muted: true);
        note.TextWrapping = TextWrapping.Wrap;
        w.Body.Children.Add(note);
        w.AddButton(L.T("Zapisz"), () => w.Close(true), primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) =>
        {
            tags.Focus();
            tags.CaretIndex = tags.Text?.Length ?? 0;
        };
        if (!await w.ShowDialog<bool>(owner)) return;

        var entered = FileLabels.Split(tags.Text ?? "");
        var text = comment?.Text;
        var (failed, after) = await Task.Run(() =>
        {
            var errors = new List<string>();
            var result = new List<LabelInfo>();
            for (int i = 0; i < items.Count; i++)
            {
                var path = items[i].FullPath;
                var merged = one ? entered : FileLabels.Merge(before[i].Tags, common, entered);
                // Bez zmian: nie pisz (dysk bez etykiet nie zgłasza wtedy błędu za samo OK).
                var newTags = merged.SequenceEqual(before[i].Tags) ? null : merged;
                var newComment = text == null || text.Trim() == before[i].Comment.Trim() ? null : text;
                if (FileLabels.Write(path, newTags, newComment) is { } error) errors.Add($"{Path.GetFileName(path)}: {error}");
                result.Add(FileLabels.Read(path));
            }
            return (errors, result);
        });
        for (int i = 0; i < items.Count; i++) items[i].Labels = after[i];
        InfoChanged?.Invoke(this); // okienko podglądu pokazuje etykiety
        App.Ops.Status(failed.Count == 0 ? L.T($"Zapisane etykiety i komentarze: {items.Count}") : L.T($"Nie zapisano: {failed.Count} z {items.Count}"));
        if (failed.Count > 0) await Dialogs.Info(owner, L.T("Etykiety i komentarz"), string.Join("\n", failed.Take(20)));
    }
}
