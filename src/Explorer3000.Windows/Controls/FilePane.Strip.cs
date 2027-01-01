using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Controls;

/// <summary>
/// Wiersz pod listą, zawsze tej samej wysokości: po lewej komunikat panelu (wyniki szukania, wczytywanie, uwaga o
/// połączeniu), po prawej gałąź gita albo przycisk do tego komunikatu. Wcześniej te rzeczy pojawiały się nad listą
/// i ją spychały. Linux: <c>FilePane.Strip.cs</c>.
/// </summary>
public partial class FilePane
{
    const double StripHeight = 28;

    /// <summary>Propozycja z przyciskiem, np. „Przełącz na FTPS”. Zamknięta krzyżykiem nie wraca.</summary>
    sealed record StripOffer(string Key, string Text, string Button, Action Run);

    /// <summary>Propozycje zamknięte krzyżykiem (klucz: udział albo serwer FTP) - do ponownego uruchomienia programu.</summary>
    static readonly HashSet<string> OffersDismissed = new(StringComparer.OrdinalIgnoreCase);

    TextBlock _note = null!, _gitText = null!, _offerText = null!;
    Button _offerButton = null!;
    Grid _offerBox = null!;
    Variants _stripRight = null!;
    StripOffer? _offer;
    string _searchNote = "";
    string? _searchNoteTip;
    bool _reloading;

    void BuildStrip()
    {
        _note = Steady.Line(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Background = System.Windows.Media.Brushes.Transparent });
        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _gitText = Steady.Line(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right });
        _gitText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        _offerText = Steady.Line(new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Center });
        _offerButton = new Wpf.Ui.Controls.Button
        {
            Content = _offerText, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, Height = 24, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        _offerButton.Click += (_, _) => _offer?.Run();
        var close = new Button
        {
            Content = "✕", Width = 24, Height = 24, MinHeight = 0, FontSize = 11, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
            ToolTip = L.T("Nie teraz (do ponownego uruchomienia programu)"),
        };
        close.Click += (_, _) =>
        {
            if (_offer is { } shown) OffersDismissed.Add(shown.Key);
            UpdateSaveHostBar();
        };
        _offerBox = new Grid { VerticalAlignment = VerticalAlignment.Center };
        _offerBox.ColumnDefinitions.Add(new ColumnDefinition());
        _offerBox.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        Grid.SetColumn(close, 1);
        _offerBox.Children.Add(_offerButton);
        _offerBox.Children.Add(close);

        _stripRight = new Variants(_gitText, _offerBox) { Margin = new Thickness(12, 0, 0, 0) };
        var strip = new Grid { Height = StripHeight, Margin = new Thickness(12, 0, 8, 4), Background = System.Windows.Media.Brushes.Transparent };
        strip.ColumnDefinitions.Add(new ColumnDefinition());
        var right = new ColumnDefinition { Width = new GridLength(0) };
        strip.ColumnDefinitions.Add(right);
        // układ: szerokość prawej części zależy tylko od szerokości panelu (pełne piksele, inaczej treść przesuwała podział o piksel)
        strip.SizeChanged += (_, e) => right.Width = new GridLength(Math.Min(240, Math.Floor(e.NewSize.Width / 2)));
        Grid.SetColumn(_stripRight, 1);
        strip.Children.Add(_note);
        strip.Children.Add(_stripRight);
        // Pod listą też jest puste miejsce folderu: prawy klik otwiera jego menu.
        strip.MouseRightButtonUp += (_, e) =>
        {
            if (_failed) return;
            Files.UnselectAll();
            FocusList();
            ShowContextMenu();
            e.Handled = true;
        };
        StripHost.Child = strip; // układ: wiersz powstaje raz i ma stałą wysokość
    }

    /// <summary>Ustawia wiersz pod listą według tego, co teraz jest ważniejsze: szukanie, wczytywanie, połączenie.</summary>
    void UpdateStrip()
    {
        bool searching = _searchNote.Length > 0;
        (string Text, string? Tip) note = searching ? (_searchNote, _searchNoteTip)
            : _reloading ? (L.T("Wczytuję…"), null)
            : _offer is { } offer ? (offer.Text, offer.Text)
            : ("", null);
        _note.Text = note.Text;
        _note.ToolTip = note.Tip;

        var action = searching || _reloading ? null : _offer;
        if (action != null)
        {
            _offerText.Text = action.Button;
            _offerButton.ToolTip = action.Button + "\n" + action.Text;
        }
        _stripRight.Show(action != null ? _offerBox : _gitText);
    }

    /// <summary>Wynik albo stan szukania pod listą.</summary>
    void SearchNote(string text, string? tip = null)
    {
        _searchNote = text;
        _searchNoteTip = tip;
        UpdateStrip();
    }
}
