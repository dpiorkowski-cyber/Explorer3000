using Explorer3000.Services;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Explorer3000.Controls;

/// <summary>Sekcja „Wyszukiwania”: zapisane z menu „Filtry” przy polu szukania. Bez nich sekcji nie ma.</summary>
public sealed partial class Sidebar
{
    public event Action<SavedSearch>? SavedSearchRequested;

    void AddSearchesSection()
    {
        if (_cfg.SavedSearches.Count == 0) return;
        bool open = _cfg.SidebarSearchesExpanded;
        _rows.Children.Add(SectionRow(L.T("Wyszukiwania"), SymbolRegular.Search24, open, v => _cfg.SidebarSearchesExpanded = v));
        if (!open) return;
        AddSection("searches", _cfg.SavedSearches.Select(saved => (saved.Name, (Func<Border>)(() => SearchRow(saved)))));
    }

    Border SearchRow(SavedSearch saved)
    {
        var scope = saved.Scope switch
        {
            1 => L.T("Z podfolderami"),
            2 => L.T("Cały komputer (Everything)"),
            3 => L.T("W treści plików"),
            _ => L.T("Ten folder"),
        };
        var tip = saved.Folder.Length > 0 ? $"{saved.Query}\n{scope}: {saved.Folder}" : $"{saved.Query}\n{scope}";
        var row = MakeRow(1, saved.Name, null, SymbolRegular.Search24, null, null, tooltip: tip);
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SavedSearchRequested?.Invoke(saved);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = SearchMenu(row, saved);
            menu.PlacementTarget = row;
            menu.IsOpen = true;
        };
        return row;
    }

    ContextMenu SearchMenu(Border row, SavedSearch saved)
    {
        var cm = new ContextMenu();
        var rename = new MenuItem { Header = L.T("Zmień nazwę…") };
        rename.Click += (_, _) =>
        {
            var dialog = new InputDialog(L.T("Zmień nazwę…"), L.T("Nazwa w pasku bocznym:"), saved.Name, ok: L.T("Zmień nazwę"), check: text => NameRules.Any(text)
                ?? (_cfg.SavedSearches.Any(s => s != saved && string.Equals(s.Name, text, StringComparison.CurrentCultureIgnoreCase)) ? L.T($"Wyszukiwanie „{text}” już jest. Wpisz inną nazwę.") : null))
            {
                Owner = Window.GetWindow(this),
            };
            if (dialog.ShowDialog() != true || dialog.Value.Trim() is not { Length: > 0 } name || name == saved.Name) return;
            saved.Name = name;
            Rebuild();
            ConfigChanged?.Invoke();
        };
        var remove = new MenuItem { Header = L.T("Usuń z listy") };
        remove.Click += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } owner || !Pieces.Confirm(owner, L.T("Usuń z listy"),
                    L.T($"Usunąć zapisane wyszukiwanie „{saved.Name}”?\nZniknie tylko ten wpis na pasku. Pliki zostają."),
                    L.T("Usuń"), L.T("Anuluj"))) return;
            _cfg.SavedSearches.Remove(saved);
            Rebuild();
            ConfigChanged?.Invoke();
        };
        cm.Items.Add(rename);
        cm.Items.Add(remove);
        AddOrderMenu(cm, row);
        return cm;
    }
}
