using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Explorer3000.Services;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// ⚙ „Okno postępu kopiowania…”: kiedy pokazywać okno postępu kopiowania / przenoszenia (według kryteriów rozmiaru
/// i liczby plików, zawsze, nigdy) i czy zamykać je samo po zakończeniu.
/// </summary>
public sealed class TransferProgressSettingsDialog : DialogBase
{
    readonly AppConfig _cfg;
    readonly RadioButton _criteria = new() { Content = L.T("Według kryteriów"), GroupName = "tp", Margin = new Thickness(0, 4, 0, 0) };
    readonly RadioButton _always = new() { Content = L.T("Zawsze"), GroupName = "tp", Margin = new Thickness(0, 8, 0, 0) };
    readonly RadioButton _never = new() { Content = L.T("Nigdy (tylko pasek stanu i powiadomienie)"), GroupName = "tp", Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBox _mb = new() { Width = 90 };
    readonly TextBox _items = new() { Width = 90 };
    readonly StackPanel _criteriaBox = new() { Margin = new Thickness(28, 8, 0, 0) };
    readonly CheckBox _autoClose = new() { Content = L.T("Zamykaj okno postępu automatycznie po zakończeniu (bez błędów)"), Margin = new Thickness(0, 16, 0, 0) };

    public TransferProgressSettingsDialog(AppConfig cfg) : base(L.T("Okno postępu kopiowania"), 560)
    {
        _cfg = cfg;
        SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        var title = Label(L.T("Kiedy pokazywać okno postępu kopiowania i przenoszenia"));
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(0, 6, 0, 4);
        body.Children.Add(title);

        body.Children.Add(_criteria);
        StackPanel Row(string before, TextBox box, string after)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var a = Label(before, size: 13);
            a.VerticalAlignment = VerticalAlignment.Center;
            a.Width = 150;
            var b = Label(after, secondary: true, size: 13);
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(a);
            row.Children.Add(box);
            row.Children.Add(b);
            return row;
        }
        _mb.Text = cfg.TransferProgressMinMb.ToString();
        _items.Text = cfg.TransferProgressMinItems.ToString();
        _criteriaBox.Children.Add(Row(L.T("Od rozmiaru danych"), _mb, "MB"));
        _criteriaBox.Children.Add(Row(L.T("albo od liczby plików"), _items, L.T("plików")));
        var slow = Label(L.T($"Okno pokaże się też, gdy kopiowanie trwa dłużej niż {AppConfig.TransferProgressSlowSeconds:0} s (wolny dysk, sieć)."), secondary: true, size: 12);
        slow.TextWrapping = TextWrapping.Wrap;
        _criteriaBox.Children.Add(slow);
        body.Children.Add(_criteriaBox);
        body.Children.Add(_always);
        body.Children.Add(_never);
        body.Children.Add(_autoClose);

        _criteria.IsChecked = cfg.TransferProgress == TransferProgressMode.Criteria;
        _always.IsChecked = cfg.TransferProgress == TransferProgressMode.Always;
        _never.IsChecked = cfg.TransferProgress == TransferProgressMode.Never;
        _autoClose.IsChecked = cfg.TransferAutoClose;
        void Update()
        {
            _criteriaBox.IsEnabled = _criteria.IsChecked == true;
            _autoClose.IsEnabled = _never.IsChecked != true;
        }
        foreach (var rb in new[] { _criteria, _always, _never }) rb.Checked += (_, _) => Update();
        Update();

        Status.Clear();
        _autoClose.ToolTip = L.T("Przy błędach okno zostaje zawsze. Gdy okno nie pokazuje się nigdy, nie ma czego zamykać.");
        ToolTipService.SetShowOnDisabled(_autoClose, true);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = L.T("Zapisz"), MinWidth = 100, IsDefault = true };
        save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        save.Foreground = Look.OnAccent;
        save.Click += (_, _) => Save();
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        SetBody(body);
    }

    void Save()
    {
        if (!Number(_mb, L.T("Od rozmiaru danych"), out var mb) || !Number(_items, L.T("albo od liczby plików"), out var items)) return;
        _cfg.TransferProgress = _always.IsChecked == true ? TransferProgressMode.Always
            : _never.IsChecked == true ? TransferProgressMode.Never : TransferProgressMode.Criteria;
        _cfg.TransferProgressMinMb = mb;
        _cfg.TransferProgressMinItems = items;
        _cfg.TransferAutoClose = _autoClose.IsChecked == true;
        DialogResult = true;
    }

    bool Number(TextBox box, string field, out int value)
    {
        if (int.TryParse(box.Text.Trim(), out value) && value >= 0) return true;
        Status.Error(L.T($"„{field}”: wpisz liczbę całkowitą, na przykład 100. Zero oznacza, że okno pokaże się zawsze."));
        box.Focus();
        box.SelectAll();
        return false;
    }
}
