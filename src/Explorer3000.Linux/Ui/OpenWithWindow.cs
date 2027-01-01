using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Otwórz za pomocą” (Linux): programy dla typu pliku (domyślny oznaczony), wszystkie programy na życzenie,
/// wyszukiwanie i „Zawsze otwieraj pliki tego typu tym programem”.
/// </summary>
public static class OpenWithWindow
{
    public static async Task<(DesktopApp App, bool Always)?> Ask(Window owner, IReadOnlyList<string> files, string mime,
        List<DesktopApp> suggested, DesktopApp? current, List<DesktopApp> all, string? reason, bool chooseDefault = false)
    {
        // chooseDefault: tylko wybór programu domyślnego dla typu (jak „Zmień…” we właściwościach w Windows), bez otwierania.
        var w = new DialogWindow(chooseDefault ? L.T("Program domyślny") : L.T("Otwórz za pomocą"), 520);
        var name = files.Count == 1 ? PathUtil.Printable(Path.GetFileName(files[0])) : L.T($"{files.Count} plików");
        var ext = Path.GetExtension(files[0]).ToLowerInvariant();
        if (chooseDefault)
            reason = ext.Length > 0 && MimeAssociations.TypeFromName(Path.GetFileName(files[0])) == mime
                ? L.T($"Którym programem otwierać pliki {ext} ({mime})? Także w innych programach (Dolphin, przeglądarka).")
                : L.T($"Którym programem otwierać pliki typu {mime}? Także w innych programach (Dolphin, przeglądarka).");

        if (reason != null)
            w.Body.Children.Add(new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
        w.Body.Children.Add(new TextBlock
        {
            Text = L.T($"{name} · typ: {mime}") + (current != null ? "\n" + L.T($"Teraz otwiera: {current.Name}") : ""),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });

        var search = new TextBox { Watermark = L.T("Szukaj programu…") };
        var showAll = new CheckBox { Content = L.T("Pokaż wszystkie programy") };
        var list = new ListBox { Height = 300 };
        var nothing = new ListMessage();
        var place = new Variants(list, nothing);
        // Typ z rozszerzenia - opis z rozszerzeniem; typ zgadnięty z treści - tylko typ. Dla nieznanego typu binarnego
        // bez tej opcji: program domyślny dla application/octet-stream otwierałby każdy nieznany plik.
        bool byName = ext.Length > 0 && MimeAssociations.TypeFromName(Path.GetFileName(files[0])) == mime;
        bool known = mime != "application/octet-stream";
        var always = new CheckBox
        {
            Content = new TextBlock
            {
                Text = !known ? L.T("Zawsze otwieraj pliki tego typu tym programem (niedostępne: nie wiadomo, jaki to typ pliku)")
                    : byName ? L.T($"Zawsze otwieraj pliki {ext} ({mime}) tym programem, także w innych programach")
                    : L.T($"Zawsze otwieraj pliki typu {mime} tym programem, także w innych programach"),
                TextWrapping = TextWrapping.Wrap,
            },
            IsEnabled = known,
            IsChecked = chooseDefault,
        };
        w.Body.Children.Add(search);
        w.Body.Children.Add(place);
        w.Body.Children.Add(showAll);
        if (!chooseDefault) w.Body.Children.Add(always);

        // Bez programów dla typu od razu wszystkie (inaczej lista byłaby pusta).
        if (suggested.Count == 0) showAll.IsChecked = true;

        void Fill()
        {
            var q = search.Text?.Trim() ?? "";
            IEnumerable<DesktopApp> source = showAll.IsChecked == true
                ? suggested.Concat(all.Where(a => !suggested.Contains(a)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
                : suggested;
            if (q.Length > 0)
                source = source.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || a.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
            list.ItemsSource = source.Select(a => new ListBoxItem
            {
                Content = new TextBlock { Text = a == current ? L.T($"{a.Name} (domyślny)") : a.Name },
                Tag = a,
            }).ToList();
            list.SelectedIndex = list.ItemCount > 0 ? 0 : -1;
            if (list.ItemCount == 0)
            {
                if (showAll.IsChecked == true) nothing.Show(L.T("Nie ma takiego programu"), L.T("Sprawdź pisownię albo zainstaluj program i otwórz to okno jeszcze raz."));
                else nothing.Show(L.T("Nie ma tu takiego programu"), L.T("Lista pokazuje tylko programy polecane dla tego typu plików."), Look.Button(L.T("Pokaż wszystkie programy"), () => showAll.IsChecked = true));
            }
            place.Show(list.ItemCount > 0 ? list : nothing);
        }
        search.TextChanged += (_, _) => Fill();
        showAll.IsCheckedChanged += (_, _) => Fill();
        Fill();

        (DesktopApp, bool)? result = null;
        void Accept()
        {
            if (list.SelectedItem is not ListBoxItem { Tag: DesktopApp app }) return;
            result = (app, always.IsChecked == true);
            w.Close(true);
        }
        var ok = w.AddButton(chooseDefault ? L.T("Ustaw jako domyślny") : L.T("Otwórz"), Accept, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        list.SelectionChanged += (_, _) => ok.IsEnabled = list.SelectedItem != null;
        list.DoubleTapped += (_, _) => Accept();
        // Strzałki z pola wyszukiwania przechodzą do listy, Enter otwiera.
        search.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && list.ItemCount > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.ItemCount - 1);
                e.Handled = true;
            }
        };
        w.Opened += (_, _) => search.Focus();
        await w.ShowOverAsync(owner);
        return result;
    }
}
