using Avalonia;
using Avalonia.Controls;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

public sealed partial class FilePane
{
    /// <summary>Przycisk „Filtry” obok szukania: menu dopisuje filtr do pola (to samo można wpisać ręcznie).</summary>
    Button FilterButton()
    {
        var button = new Button { Content = L.T("Filtry"), Padding = new Thickness(9, 4), Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(button, L.T("Typ, rozmiar i data. Można też wpisać, np. typ:pdf rozmiar:>100MB"));
        // Menu budowane przy każdym otwarciu, żeby zaznaczenia odpowiadały temu, co jest w polu.
        button.Click += (_, _) => FilterMenu().ShowAt(button);
        return button;
    }

    /// <summary>Wartość filtra po polsku i po angielsku oraz napis w menu.</summary>
    record FilterChoice(string Pl, string En, string Label);

    MenuFlyout FilterMenu()
    {
        var menu = new MenuFlyout();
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
        if (LabelsHere) menu.Items.Add(LabelGroup());
        menu.Items.Add(new Separator());
        var save = new MenuItem { Header = L.T("Zapisz wyszukiwanie…"), IsEnabled = !string.IsNullOrWhiteSpace(_searchBox.Text) };
        save.Click += (_, _) => _ = SaveSearchAsync();
        menu.Items.Add(save);
        return menu;
    }

    /// <summary>Etykiety użyte w tym folderze; inne (z podfolderów) można wpisać jako <c>etykieta:nazwa</c>.</summary>
    MenuItem LabelGroup()
    {
        var tags = FolderTags();
        if (SearchQuery.Value(_searchBox.Text, SearchQuery.Field.Label) is { } chosen && !tags.Contains(chosen, StringComparer.CurrentCultureIgnoreCase)) tags.Add(chosen);
        var group = FilterGroup(L.T("Etykieta"), SearchQuery.Field.Label, L.T("Dowolna"), tags.Select(t => new FilterChoice(t, t, t)).ToArray());
        if (tags.Count == 0) group.Items.Add(new MenuItem { Header = L.T("W tym folderze nie ma etykiet"), IsEnabled = false });
        return group;
    }

    MenuItem FilterGroup(string header, SearchQuery.Field field, string any, params FilterChoice[] choices)
    {
        var current = SearchQuery.Value(_searchBox.Text, field);
        var group = new MenuItem { Header = header };
        var none = new MenuItem { Header = any, ToggleType = MenuItemToggleType.Radio, IsChecked = current == null };
        none.Click += (_, _) => SetFilter(field, null);
        group.Items.Add(none);
        foreach (var choice in choices)
        {
            var item = new MenuItem
            {
                Header = choice.Label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(current, choice.Pl, StringComparison.OrdinalIgnoreCase) || string.Equals(current, choice.En, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) => SetFilter(field, L.IsEnglish ? choice.En : choice.Pl);
            group.Items.Add(item);
        }
        return group;
    }

    /// <summary>Wyszukiwanie zapisane w pasku bocznym: okno prosi o nazwę, ta sama nazwa zastępuje stare.</summary>
    public event Action<SavedSearch>? SaveSearchRequested;

    async Task SaveSearchAsync()
    {
        var query = (_searchBox.Text ?? "").Trim();
        if (query.Length == 0 || TopLevel.GetTopLevel(this) is not Window owner) return;
        int scope = Math.Max(0, _searchScope.SelectedIndex);
        var folder = scope == 2 || IsThisPc ? "" : State.CurrentPath;
        var name = (await Dialogs.Input(owner, L.T("Zapisz wyszukiwanie"), L.T("Nazwa w pasku bocznym:"), query, ok: L.T("Zapisz"), check: NameRules.Any))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        SaveSearchRequested?.Invoke(new SavedSearch { Name = name, Query = query, Scope = scope, Folder = folder });
    }

    /// <summary>Otwiera zapisane wyszukiwanie w tym panelu. False, gdy jego folderu już nie ma.</summary>
    public bool RunSaved(SavedSearch saved)
    {
        if (saved.Folder.Length > 0 && !NavigateTo(saved.Folder)) return false;
        if (IsThisPc && !NavigateTo(KnownPaths.Profile)) return false;
        _searchScope.SelectedIndex = saved.Scope;
        ShowSearch(saved.Query);
        // Kursor na końcu: dopisywane litery nie mogą wpaść przed filtr.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _searchBox.CaretIndex = _searchBox.Text?.Length ?? 0);
        _searchTimer.Stop();
        RunSearch(immediate: true);
        return true;
    }

    void SetFilter(SearchQuery.Field field, string? value)
    {
        _searchBox.Text = SearchQuery.With(_searchBox.Text, field, value, L.IsEnglish);
        _searchBox.CaretIndex = _searchBox.Text.Length;
        _searchBox.Focus();
    }
}
