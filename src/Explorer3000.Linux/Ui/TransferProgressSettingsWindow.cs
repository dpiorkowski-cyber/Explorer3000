using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// ⚙ „Okno postępu kopiowania…” (jak w wersji Windows): kiedy pokazywać okno postępu kopiowania / przenoszenia
/// (według kryteriów rozmiaru i liczby plików, zawsze, nigdy) i czy zamykać je samo po zakończeniu.
/// </summary>
public sealed class TransferProgressSettingsWindow : DialogWindow
{
    readonly AppConfig _cfg;
    readonly RadioButton _criteria = new() { Content = L.T("Według kryteriów"), GroupName = "tp" };
    readonly RadioButton _always = new() { Content = L.T("Zawsze"), GroupName = "tp" };
    readonly RadioButton _never = new() { Content = L.T("Nigdy (tylko pasek stanu i powiadomienie)"), GroupName = "tp" };
    readonly TextBox _mb = new() { Width = 90 };
    readonly TextBox _items = new() { Width = 90 };
    readonly StackPanel _criteriaBox = new() { Spacing = 6, Margin = new Thickness(28, 0, 0, 0) };
    readonly CheckBox _autoClose = new() { Content = L.T("Zamykaj okno postępu automatycznie po zakończeniu (bez błędów)") };

    public TransferProgressSettingsWindow(AppConfig cfg) : base(L.T("Okno postępu kopiowania"), 560)
    {
        _cfg = cfg;
        Body.Children.Add(Look.Text(L.T("Kiedy pokazywać okno postępu kopiowania i przenoszenia"), 14, bold: true));
        Body.Children.Add(_criteria);
        StackPanel Row(string before, TextBox box, string after)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var a = Look.Text(before, 13);
            a.Width = 150;
            row.Children.Add(a);
            row.Children.Add(box);
            row.Children.Add(Look.Text(after, 13, muted: true));
            return row;
        }
        _mb.Text = cfg.TransferProgressMinMb.ToString();
        _items.Text = cfg.TransferProgressMinItems.ToString();
        _criteriaBox.Children.Add(Row(L.T("Od rozmiaru danych"), _mb, "MB"));
        _criteriaBox.Children.Add(Row(L.T("albo od liczby plików"), _items, L.T("plików")));
        _criteriaBox.Children.Add(Look.Text(L.T($"Okno pokaże się też, gdy kopiowanie trwa dłużej niż {AppConfig.TransferProgressSlowSeconds:0} s (wolny dysk, sieć)."), 12, muted: true));
        Body.Children.Add(_criteriaBox);
        Body.Children.Add(_always);
        Body.Children.Add(_never);
        _autoClose.Margin = new Thickness(0, 8, 0, 0);
        Body.Children.Add(_autoClose);
        Status.Clear();

        _criteria.IsChecked = cfg.TransferProgress == TransferProgressMode.Criteria;
        _always.IsChecked = cfg.TransferProgress == TransferProgressMode.Always;
        _never.IsChecked = cfg.TransferProgress == TransferProgressMode.Never;
        _autoClose.IsChecked = cfg.TransferAutoClose;
        ToolTip.SetTip(_autoClose, L.T("Przy błędach okno zostaje zawsze. Gdy okno nie pokazuje się nigdy, nie ma czego zamykać."));
        ToolTip.SetShowOnDisabled(_autoClose, true);
        void Update()
        {
            _criteriaBox.IsEnabled = _criteria.IsChecked == true;
            _autoClose.IsEnabled = _never.IsChecked != true;
        }
        foreach (var rb in new[] { _criteria, _always, _never }) rb.IsCheckedChanged += (_, _) => Update();
        Update();

        AddButton(L.T("Zapisz"), Save, primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
    }

    void Save()
    {
        if (!Number(_mb, L.T("Od rozmiaru danych"), out var mb) || !Number(_items, L.T("albo od liczby plików"), out var items)) return;
        _cfg.TransferProgress = _always.IsChecked == true ? TransferProgressMode.Always
            : _never.IsChecked == true ? TransferProgressMode.Never : TransferProgressMode.Criteria;
        _cfg.TransferProgressMinMb = mb;
        _cfg.TransferProgressMinItems = items;
        _cfg.TransferAutoClose = _autoClose.IsChecked == true;
        Close(true);
    }

    bool Number(TextBox box, string field, out int value)
    {
        if (int.TryParse((box.Text ?? "").Trim(), out value) && value >= 0) return true;
        Status.Error(L.T($"„{field}”: wpisz liczbę całkowitą, na przykład 100. Zero oznacza, że okno pokaże się zawsze."));
        box.Focus();
        box.SelectAll();
        return false;
    }
}
