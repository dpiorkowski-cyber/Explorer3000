using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Wiersz pod listą, zawsze tej samej wysokości: po lewej komunikat panelu (wyniki szukania, wczytywanie, pliki, których nie
/// widać, uwaga o połączeniu), po prawej gałąź gita albo przycisk do tego komunikatu. Wcześniej te rzeczy pojawiały się nad
/// listą i ją spychały.
/// </summary>
public sealed partial class FilePane
{
    const double StripHeight = 28;

    /// <summary>Propozycja z przyciskiem, np. „Przełącz na FTPS”. Zamknięta krzyżykiem nie wraca.</summary>
    sealed record StripOffer(string Key, string Text, string Details, string Button, Action Run);

    TextBlock _note = null!, _gitText = null!, _offerText = null!;
    Button _offerButton = null!;
    Grid _offerBox = null!;
    Variants _stripRight = null!;
    StripOffer? _offer, _searchOffer;
    string _searchNote = "";
    string? _searchNoteTip;
    bool _reloading;

    Control BuildStrip()
    {
        _note = Steady.Line(Look.Text("", 12, muted: true));
        _note.VerticalAlignment = VerticalAlignment.Center;
        _note.Background = Brushes.Transparent; // dymek także między literami

        _gitText = Steady.Line(Look.Text("", 12, muted: true));
        _gitText.TextAlignment = TextAlignment.Right;
        _gitText.VerticalAlignment = VerticalAlignment.Center;

        _offerText = Steady.Line(new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Center });
        _offerButton = new Button { Content = _offerText, Height = 24, Padding = new Thickness(8, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
        _offerButton.Classes.Add("accent");
        _offerButton.Click += (_, _) => (_searchOffer ?? _offer)?.Run();
        var close = new Button { Content = "✕", Width = 24, Height = 24, FontSize = 11, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(close, L.T("Nie teraz (do ponownego uruchomienia programu)"));
        close.Click += (_, _) =>
        {
            if ((_searchOffer ?? _offer) is { } shown) OffersDismissed.Add(shown.Key);
            _searchOffer = null;
            UpdateOffer();
        };
        _offerBox = new Grid { ColumnDefinitions = new ColumnDefinitions("*,28"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(close, 1);
        _offerBox.Children.Add(_offerButton);
        _offerBox.Children.Add(close);

        _stripRight = new Variants(_gitText, _offerBox) { Margin = new Thickness(12, 0, 0, 0) };
        var columns = new ColumnDefinitions("*,*");
        columns[1].MaxWidth = 240;
        var strip = new Grid { Height = StripHeight, ColumnDefinitions = columns, Margin = new Thickness(12, 0, 8, 4), Background = Brushes.Transparent };
        Grid.SetColumn(_stripRight, 1);
        strip.Children.Add(_note);
        strip.Children.Add(_stripRight);
        // Pod listą też jest puste miejsce folderu: prawy klik otwiera jego menu.
        strip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(strip).Properties.IsRightButtonPressed || _failed) return;
            _grid.SelectedItems.Clear();
            FocusList();
            ShowContextMenu();
            e.Handled = true;
        };
        return strip;
    }

    /// <summary>Ustawia wiersz pod listą według tego, co teraz jest ważniejsze: szukanie, wczytywanie, połączenie, nieczytelne nazwy.</summary>
    void UpdateStrip()
    {
        var unreadable = _unreadable > 0 && !_resultsMode && !_failed ? UnreadableNames.Text(_unreadable) : null;
        (string Text, string? Tip) note = Searching && _searchNote.Length > 0 ? (_searchNote, _searchNoteTip)
            : _reloading ? (L.T("Wczytuję…"), null)
            : _offer is { } offer ? (unreadable == null ? offer.Text : offer.Text + " · " + unreadable, unreadable == null ? offer.Details : offer.Details + "\n\n" + UnreadableNames.Explanation)
            : unreadable != null ? (unreadable, UnreadableNames.Explanation)
            : ("", null);
        _note.Text = note.Text;
        ToolTip.SetTip(_note, note.Tip);

        var action = Searching && _searchNote.Length > 0 ? _searchOffer : _reloading ? null : _offer;
        if (action != null)
        {
            _offerText.Text = action.Button;
            ToolTip.SetTip(_offerButton, action.Button + "\n" + action.Details);
        }
        _stripRight.Show(action != null ? _offerBox : _gitText);
    }

    /// <summary>Wynik albo stan szukania pod listą.</summary>
    void SearchNote(string text, string? tip = null, StripOffer? offer = null)
    {
        _searchNote = text;
        _searchNoteTip = tip;
        _searchOffer = offer is { } o && !OffersDismissed.Contains(o.Key) ? o : null;
        UpdateStrip();
    }
}
