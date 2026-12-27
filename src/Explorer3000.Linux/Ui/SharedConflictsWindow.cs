using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Wybór wersji dla ustawień zmienionych na obu komputerach. Zamknięcie bez wyboru niczego nie zmienia.</summary>
public sealed class SharedConflictsWindow : DialogWindow
{
    readonly List<(string Key, RadioButton Here, RadioButton There)> _rows = [];
    Dictionary<string, SharedSide>? _choices;

    SharedConflictsWindow(SharedSettingsSync.Plan plan) : base(L.T("Zmienione na obu komputerach"), 640)
    {
        var there = plan.OtherComputer is { } name ? L.T($"Drugi komputer ({name})") : L.T("Drugi komputer");
        Body.Children.Add(Look.Text(L.T("Te ustawienia zmieniono i tutaj, i na drugim komputerze. Wybierz, co zostaje na obu. Pozostałe zmiany połączą się same."), 13));
        var all = new WrapPanel();
        var mine = Look.Button(L.T("Wszystkie z tego komputera"), () => All(SharedSide.Here));
        mine.Margin = new Thickness(0, 0, 8, 0);
        all.Children.Add(mine);
        all.Children.Add(Look.Button(L.T("Wszystkie z drugiego komputera"), () => All(SharedSide.There)));
        Body.Children.Add(all);
        var list = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 0) };
        foreach (var c in plan.Conflicts)
        {
            RadioButton Option(string who, string text) => new()
            {
                GroupName = c.Key,
                Content = new TextBlock { Text = $"{who}: {text}", TextWrapping = TextWrapping.Wrap },
            };
            var (left, right) = (Option(L.T("Na tym komputerze"), c.Here), Option(there, c.There));
            left.IsChecked = true;
            _rows.Add((c.Key, left, right));
            var title = Look.Text(char.ToUpper(c.Name[0]) + c.Name[1..], 14, bold: true);
            list.Children.Add(new StackPanel { Children = { title, left, right } });
        }
        Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380 });
        AddButton(L.T("Synchronizuj"), () =>
        {
            _choices = _rows.ToDictionary(r => r.Key, r => r.There.IsChecked == true ? SharedSide.There : SharedSide.Here);
            Close(true);
        }, primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
    }

    void All(SharedSide side)
    {
        foreach (var (_, here, there) in _rows) (side == SharedSide.Here ? here : there).IsChecked = true;
    }

    /// <summary>Null = anulowano.</summary>
    public static async Task<IReadOnlyDictionary<string, SharedSide>?> AskAsync(Window owner, SharedSettingsSync.Plan plan)
    {
        var w = new SharedConflictsWindow(plan);
        await w.ShowOverAsync(owner);
        return w._choices;
    }
}
