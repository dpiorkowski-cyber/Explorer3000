using Avalonia.Controls;
using Avalonia.Input;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

public sealed partial class Sidebar
{
    void AddSearchesSection()
    {
        if (_cfg.SavedSearches.Count == 0) return;
        bool open = _cfg.SidebarSearchesExpanded;
        _rows.Children.Add(MakeRow(0, L.T("Wyszukiwania"), Look.Symbol(Look.Sym.Search, 16, Look.Muted), open, v =>
        {
            _cfg.SidebarSearchesExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        }));
        if (!open) return;
        AddSection("searches", _cfg.SavedSearches.Select(saved => (saved.Name, (Func<Border>)(() => SearchRow(saved)))));
    }

    Border SearchRow(SavedSearch saved)
    {
        var scope = saved.Scope switch
        {
            1 => L.T("Z podfolderami"),
            2 => L.T("Cały komputer (plocate)"),
            3 => L.T("W treści plików"),
            _ => L.T("Ten folder"),
        };
        var tip = saved.Folder.Length > 0 ? $"{saved.Query}\n{scope}: {saved.Folder}" : $"{saved.Query}\n{scope}";
        var row = MakeRow(1, saved.Name, Look.Symbol(Look.Sym.Search, 14, Look.Muted), null, null, tip);
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Right)
            {
                e.Handled = true;
                SearchMenu(row, saved).Open(row);
                return;
            }
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            SavedSearchRequested?.Invoke(saved);
        };
        return row;
    }

    ContextMenu SearchMenu(Border row, SavedSearch saved)
    {
        var cm = new ContextMenu();
        var rename = new MenuItem { Header = L.T("Zmień nazwę…") };
        rename.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var name = (await Dialogs.Input(owner, L.T("Zmień nazwę…"), L.T("Nazwa w pasku bocznym:"), saved.Name, ok: L.T("Zmień nazwę"), check: text => NameRules.Any(text)
                ?? (_cfg.SavedSearches.Any(s => s != saved && string.Equals(s.Name, text, StringComparison.CurrentCultureIgnoreCase)) ? L.T($"Wyszukiwanie „{text}” już jest. Wpisz inną nazwę.") : null)))?.Trim();
            if (string.IsNullOrEmpty(name) || name == saved.Name) return;
            saved.Name = name;
            Rebuild();
            ConfigChanged?.Invoke();
        };
        var remove = new MenuItem { Header = L.T("Usuń z listy") };
        remove.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner || !await Dialogs.Confirm(owner, L.T("Usuń z listy"),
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
