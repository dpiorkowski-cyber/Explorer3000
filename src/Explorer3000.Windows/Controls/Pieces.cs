using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Controls;

/// <summary>Kawałki wspólne okien budowanych w kodzie. Linux: <c>Look</c> i <c>Pieces</c>.</summary>
static class Pieces
{
    /// <summary>Zawijany tekst w kolorze motywu.</summary>
    public static TextBlock Text(string text, double size = 14, bool bold = false, bool muted = false, Brush? color = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        if (bold) t.FontWeight = FontWeights.SemiBold;
        if (color != null) t.Foreground = color;
        else t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }

    /// <summary>Jedna linia zwykłego tekstu: za długi kończy się wielokropkiem, całość w dymku.</summary>
    public static TextBlock Line(string text, double size, bool bold = false, bool muted = false) => Steady.Line(Text(text, size, bold, muted));

    /// <summary>Pozycja listy wyboru o stałej szerokości: długa nazwa kończy się wielokropkiem.</summary>
    public static DataTemplate ShortText()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        return new DataTemplate { VisualTree = text };
    }

    /// <summary>Napis na środku pustej listy.</summary>
    public static TextBlock Empty(string text)
    {
        var t = Text(text, 13, muted: true);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextAlignment = TextAlignment.Center;
        t.Margin = new Thickness(20, 0, 20, 0);
        return t;
    }

    /// <summary>Odcisk klucza albo certyfikatu: cały na widoku i do zaznaczenia.</summary>
    public static TextBox Fingerprint(string text, double size = 12) =>
        new() { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = size };

    /// <summary>Wiersze z danych, tylko do czytania: bez zaznaczenia i podświetlenia, które obiecywałyby wybór. Rysuje tylko widoczne.</summary>
    public static ListBox ReadOnlyRows(System.Collections.IEnumerable items, DataTemplate row, double height)
    {
        var list = new ListBox
        {
            ItemsSource = items, ItemTemplate = row, ItemContainerStyle = PlainItem, Height = height, IsTabStop = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        return list;
    }

    static readonly Style PlainItem = (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
          <Setter Property="Focusable" Value="False" />
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><ContentPresenter Margin="8,0,14,0" /></ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    /// <summary>Wybór po skutku: karta z nazwą i jednym zdaniem pod nią. Klika się całą, wybrana ma ramkę w kolorze głównym.</summary>
    public static Border ChoiceCard(RadioButton radio, string title, string help)
    {
        var note = Text(help, 12, muted: true);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 1, 0, 0);
        radio.Content = new StackPanel { Children = { Text(title, 14), note } };
        System.Windows.Automation.AutomationProperties.SetName(radio, title);
        radio.HorizontalAlignment = HorizontalAlignment.Stretch;
        radio.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        radio.VerticalContentAlignment = VerticalAlignment.Center;
        radio.Padding = new Thickness(8, 6, 8, 6);
        var card = new Border { Child = radio, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), Padding = new Thickness(8, 0, 0, 0) };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        void Mark() => card.SetResourceReference(Border.BorderBrushProperty, radio.IsChecked == true ? "E3AccentTextBrush" : "ControlStrokeColorDefaultBrush");
        radio.Checked += (_, _) => Mark();
        radio.Unchecked += (_, _) => Mark();
        Mark();
        return card;
    }

    /// <summary>Wiersz „Nazwa: pole, przyciski”: nazwy stoją jedna pod drugą w kolumnie stałej szerokości.</summary>
    public static Grid FormRow(string label, double width, FrameworkElement field, params FrameworkElement[] buttons)
    {
        var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var name = Text(label, 13);
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        foreach (var b in buttons)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            b.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(b, row.ColumnDefinitions.Count - 1);
            row.Children.Add(b);
        }
        return row;
    }

    /// <summary>Mały przycisk w nagłówku wąskiego panelu.</summary>
    public static Button Small(object content, string? tip = null) => new()
    {
        Content = content, ToolTip = tip, FontSize = 12, Padding = new Thickness(8, 0, 8, 0), MinHeight = 0, Height = 24, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
    };

    /// <summary>„Więcej ▾”: rzadsze czynności w menu, każda z nazwą, zamiast rzędu ikonek bez podpisów.</summary>
    public static Button More(Action<Button> open)
    {
        var b = Small(L.T("Więcej ▾"));
        b.Click += (_, _) => open(b);
        return b;
    }

    /// <summary>Lista gotowych wierszy na stałą wysokość: dołożony albo usunięty wiersz nie rusza niczego pod nią.</summary>
    public static ListBox Rows(double height)
    {
        var list = new ListBox { Height = height, HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled); // długi tekst skraca się w wierszu
        return list;
    }

    /// <summary>Pasek przewijania leży tu na treści, więc wiersze i nagłówki tabeli zostawiają mu miejsce z prawej.</summary>
    public const double BarRoom = 14;

    static readonly DependencyProperty UsualTipProperty = DependencyProperty.RegisterAttached("UsualTip", typeof(object), typeof(Pieces));
    static readonly DependencyProperty ReasonProperty = DependencyProperty.RegisterAttached("Reason", typeof(bool), typeof(Pieces), new PropertyMetadata(false));

    /// <summary>Niedostępna opcja jest szara i mówi, dlaczego.</summary>
    public static void Enable(FrameworkElement c, bool on, string reason)
    {
        if (c is DataGrid)
        {
            // Nieaktywna tabela z WPF-UI robi się cała biała, także w ciemnym motywie, więc zostaje włączona, tylko nie reaguje.
            c.IsHitTestVisible = on;
            c.Opacity = on ? 1 : 0.5;
            KeyboardNavigation.SetTabNavigation(c, on ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
            return;
        }
        c.IsEnabled = on;
        ToolTipService.SetShowOnDisabled(c, true);
        // Zwykły dymek opcji wraca, gdy znowu działa.
        if (!on)
        {
            if (!(bool)c.GetValue(ReasonProperty)) c.SetValue(UsualTipProperty, c.ToolTip);
            c.SetValue(ReasonProperty, true);
            c.ToolTip = reason;
        }
        else if ((bool)c.GetValue(ReasonProperty))
        {
            c.SetValue(ReasonProperty, false);
            c.ToolTip = c.GetValue(UsualTipProperty);
        }
    }

    /// <summary>Kopiowanie do schowka; skutek widać na samym przycisku.</summary>
    public static Button CopyButton(Func<string> text, string? label = null)
    {
        string copy = label ?? L.T("Kopiuj"), copied = L.T("Skopiowano");
        var button = Steady.Captions(new Button { Content = copy }, copy, copied);
        button.Click += (_, _) =>
        {
            Copy(text());
            button.Content = copied;
            var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            back.Tick += (_, _) => { back.Stop(); button.Content = copy; };
            back.Start();
        };
        return button;
    }

    public static void Copy(string text)
    {
        try { System.Windows.Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { } // schowek zajęty przez inny program
    }

    /// <summary>Pytanie z podpisanymi przyciskami; true = pierwszy. Enter i Esc rezygnują. Linux: <c>Dialogs.Confirm</c>.</summary>
    /// <param name="danger">Zgody nie da się cofnąć: przycisk jest czerwony.</param>
    public static bool Confirm(Window? owner, string title, string text, string yes, string? no = null, bool danger = false) =>
        Dialogs.ChoiceDialog.Confirm(owner, title, text, yes, no ?? L.T("Anuluj"), danger);
}
