using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Wybór wersji dla ustawień zmienionych na obu komputerach. Zamknięcie bez wyboru niczego nie zmienia.</summary>
public sealed class SharedConflictsDialog : DialogBase
{
    readonly List<(string Key, RadioButton Here, RadioButton There)> _rows = [];

    SharedConflictsDialog(SharedSettingsSync.Plan plan) : base(L.T("Zmienione na obu komputerach"), 640)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var there = plan.OtherComputer is { } name ? L.T($"Drugi komputer ({name})") : L.T("Drugi komputer");
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T("Te ustawienia zmieniono i tutaj, i na drugim komputerze. Wybierz, co zostaje na obu. Pozostałe zmiany połączą się same."), size: 13));
        var mine = new Button { Content = L.T("Wszystkie z tego komputera"), Margin = new Thickness(0, 0, 8, 0) };
        mine.Click += (_, _) => All(SharedSide.Here);
        var others = new Button { Content = L.T("Wszystkie z drugiego komputera") };
        others.Click += (_, _) => All(SharedSide.There);
        body.Children.Add(new WrapPanel { Margin = new Thickness(0, 10, 0, 4), Children = { mine, others } });
        var list = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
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
            var title = Label(char.ToUpper(c.Name[0]) + c.Name[1..]);
            title.FontWeight = FontWeights.SemiBold;
            title.Margin = new Thickness(0, 8, 0, 2);
            list.Children.Add(title);
            list.Children.Add(left);
            list.Children.Add(right);
        }
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var ok = new Wpf.Ui.Controls.Button { Content = L.T("Synchronizuj"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, IsCancel = true };
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { ok, cancel },
        });
        SetBody(body);
    }

    void All(SharedSide side)
    {
        foreach (var (_, here, there) in _rows) (side == SharedSide.Here ? here : there).IsChecked = true;
    }

    /// <summary>Null = anulowano.</summary>
    public static IReadOnlyDictionary<string, SharedSide>? Ask(Window owner, SharedSettingsSync.Plan plan)
    {
        var dialog = new SharedConflictsDialog(plan) { Owner = owner };
        return dialog.ShowDialog() == true
            ? dialog._rows.ToDictionary(r => r.Key, r => r.There.IsChecked == true ? SharedSide.There : SharedSide.Here)
            : null;
    }
}
