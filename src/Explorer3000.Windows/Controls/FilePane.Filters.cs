using System.Windows;
using System.Windows.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>Przycisk „Filtry” obok szukania i zapisane wyszukiwania.</summary>
public partial class FilePane
{
    /// <summary>Menu budowane przy każdym otwarciu, żeby zaznaczenia odpowiadały temu, co jest w polu.</summary>
    void Filters_Click(object sender, RoutedEventArgs e)
    {
        var menu = FilterMenu();
        menu.PlacementTarget = FiltersButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Wartość filtra po polsku i po angielsku oraz napis w menu.</summary>
    record FilterChoice(string Pl, string En, string Label);

    ContextMenu FilterMenu()
    {
        var menu = new ContextMenu();
        var yearAgo = "<" + DateTime.Today.AddDays(-364).ToString("yyyy-MM-dd");
        menu.Items.Add(FilterGroup(L.T("Typ"), SearchQuery.Field.Type, L.T("Dowolny"),
            new("obraz", "image", L.T("Obrazy")), new("wideo", "video", L.T("Wideo")), new("muzyka", "audio", L.T("Muzyka")),
            new("dokument", "document", L.T("Dokumenty")), new("pdf", "pdf", "PDF"), new("arkusz", "sheet", L.T("Arkusze")),
            new("archiwum", "archive", L.T("Archiwa")), new("kod", "code", L.T("Pliki z kodem")), new("folder", "folder", L.T("Foldery"))));
        menu.Items.Add(FilterGroup(L.T("Rozmiar"), SearchQuery.Field.Size, L.T("Dowolny"),
            new(">1MB", ">1MB", L.T("ponad 1 MB")), new(">10MB", ">10MB", L.T("ponad 10 MB")), new(">100MB", ">100MB", L.T("ponad 100 MB")),
            new(">1GB", ">1GB", L.T("ponad 1 GB")), new("<1MB", "<1MB", L.T("poniżej 1 MB"))));
        // i18n: bez tłumaczenia
        menu.Items.Add(FilterGroup(L.T("Data zmiany"), SearchQuery.Field.Date, L.T("Dowolna"),
            // i18n: bez tłumaczenia
            new("dzisiaj", "today", L.T("Dzisiaj")), new("tydzień", "week", L.T("Ostatnie 7 dni")), new("miesiąc", "month", L.T("Ostatnie 30 dni")),
            new("rok", "year", L.T("Ostatni rok")), new(yearAgo, yearAgo, L.T("Starsze niż rok"))));
        menu.Items.Add(new Separator());
        var save = new MenuItem { Header = L.T("Zapisz wyszukiwanie…"), IsEnabled = !string.IsNullOrWhiteSpace(SearchBox.Text) };
        save.Click += (_, _) => SaveSearch();
        menu.Items.Add(save);
        return menu;
    }

    MenuItem FilterGroup(string header, SearchQuery.Field field, string any, params FilterChoice[] choices)
    {
        var current = SearchQuery.Value(SearchBox.Text, field);
        var group = new MenuItem { Header = header };
        var none = new MenuItem { Header = any, IsCheckable = true, IsChecked = current == null };
        none.Click += (_, _) => SetFilter(field, null);
        group.Items.Add(none);
        foreach (var choice in choices)
        {
            var item = new MenuItem
            {
                Header = choice.Label,
                IsCheckable = true,
                IsChecked = string.Equals(current, choice.Pl, StringComparison.OrdinalIgnoreCase) || string.Equals(current, choice.En, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) => SetFilter(field, L.IsEnglish ? choice.En : choice.Pl);
            group.Items.Add(item);
        }
        return group;
    }

    void SetFilter(SearchQuery.Field field, string? value)
    {
        SearchBox.Text = SearchQuery.With(SearchBox.Text, field, value, L.IsEnglish);
        SearchBox.CaretIndex = SearchBox.Text.Length;
        SearchBox.Focus();
    }

    /// <summary>Wyszukiwanie zapisane w pasku bocznym: okno prosi o nazwę, ta sama nazwa zastępuje stare.</summary>
    public event Action<SavedSearch>? SaveSearchRequested;

    void SaveSearch()
    {
        var query = SearchBox.Text.Trim();
        if (query.Length == 0 || Window.GetWindow(this) is not { } owner) return;
        int scope = Scope;
        var folder = scope == 2 || IsThisPc ? "" : State.CurrentPath;
        var dialog = new InputDialog(L.T("Zapisz wyszukiwanie"), L.T("Nazwa w pasku bocznym:"), query, ok: L.T("Zapisz"), check: NameRules.Any) { Owner = owner };
        if (dialog.ShowDialog() != true || dialog.Value.Trim() is not { Length: > 0 } name) return;
        SaveSearchRequested?.Invoke(new SavedSearch { Name = name, Query = query, Scope = scope, Folder = folder });
    }

    /// <summary>Otwiera zapisane wyszukiwanie w tym panelu. False, gdy jego folderu już nie ma.</summary>
    public bool RunSaved(SavedSearch saved)
    {
        if (saved.Folder.Length > 0 && !NavigateTo(saved.Folder)) return false;
        if (IsThisPc && !NavigateTo(KnownPaths.Profile)) return false;
        SearchScope.SelectedIndex = saved.Scope;
        ShowSearch(saved.Query);
        // Kursor na końcu: dopisywane litery nie mogą wpaść przed filtr.
        SearchBox.CaretIndex = SearchBox.Text.Length;
        _searchTimer.Stop();
        RunSearch(immediate: true);
        return true;
    }
}
