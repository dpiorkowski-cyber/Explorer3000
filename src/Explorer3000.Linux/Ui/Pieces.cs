using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Kawałki wspólne dla okien hostów, haseł, kluczy i udostępniania.</summary>
static class Pieces
{
    /// <summary>
    /// Pola okna z podpisami po lewej. Pole bez przycisku obok sięga prawej krawędzi. Kolumna przycisków ma w każdym
    /// oknie stałą treść, więc jej szerokość się nie zmienia.
    /// </summary>
    public static Grid Form(out Action<string, Control, Control?> row, double label = 140)
    {
        var grid = new Grid { ColumnDefinitions = [new(label, GridUnitType.Pixel), new(GridLength.Star), new(GridLength.Auto)] };
        row = (text, control, extra) =>
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4), Opacity = 0.75 };
            control.Margin = new Thickness(0, 3);
            Grid.SetRow(l, r);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            if (extra == null)
            {
                Grid.SetColumnSpan(control, 2);
                return;
            }
            extra.Margin = new Thickness(6, 3, 0, 3);
            Grid.SetRow(extra, r);
            Grid.SetColumn(extra, 2);
            grid.Children.Add(extra);
        };
        return grid;
    }

    /// <summary>Jedna linia zwykłego tekstu (nie ścieżki): za długi kończy się wielokropkiem.</summary>
    public static TextBlock Line(string text, double size, bool bold = false, bool muted = false)
    {
        var t = Steady.Line(Look.Text(text, size, bold, muted));
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    /// <summary>Pozycje listy rozwijanej: za długa kończy się wielokropkiem (zwykła urywała się w pół litery), całość w dymku.</summary>
    public static readonly IDataTemplate ShortText = new FuncDataTemplate<object>(item => item is not Control, (item, _) =>
        new TextBlock { Text = item?.ToString(), TextTrimming = TextTrimming.CharacterEllipsis });

    /// <summary>Napis na środku pustej listy.</summary>
    public static TextBlock Empty(string text)
    {
        var t = Look.Text(text, 13, muted: true);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.TextAlignment = TextAlignment.Center;
        t.Margin = new Thickness(20, 0);
        return t;
    }

    /// <summary>Odcisk klucza albo certyfikatu: cały na widoku i do zaznaczenia.</summary>
    public static TextBox Fingerprint(string text, double size = 12) =>
        new() { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), FontSize = size };

    /// <summary>Lista gotowych wierszy na stałą wysokość: dołożony albo usunięty wiersz nie rusza niczego pod nią.</summary>
    public static ListBox Rows(double height)
    {
        var list = new ListBox { Height = height };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled); // długi tekst skraca się w wierszu
        return list;
    }

    /// <summary>Wybór po skutku: karta z nazwą i jednym zdaniem pod nią. Klika się całą, wybrana ma ramkę w kolorze głównym.</summary>
    public static Border ChoiceCard(RadioButton radio, string title, string help)
    {
        var note = Look.Text(help, 12, muted: true);
        note.TextWrapping = TextWrapping.Wrap;
        radio.Content = new StackPanel { Spacing = 1, Children = { Look.Text(title, 14), note } };
        Avalonia.Automation.AutomationProperties.SetName(radio, title);
        radio.HorizontalAlignment = HorizontalAlignment.Stretch;
        radio.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        radio.VerticalContentAlignment = VerticalAlignment.Center;
        radio.Padding = new Thickness(8, 6);
        var card = new Border { Child = radio, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), Background = Look.Card, Padding = new Thickness(8, 0, 0, 0) };
        void Mark() => card.BorderBrush = radio.IsChecked == true ? Look.AccentText : Look.Stroke;
        radio.IsCheckedChanged += (_, _) => Mark();
        Mark();
        return card;
    }

    /// <summary>Mały przycisk w nagłówku wąskiego panelu.</summary>
    public static Button Small(object content, string? tip = null)
    {
        var b = new Button { Content = content, FontSize = 12, Padding = new Thickness(8, 0), MinHeight = 0, Height = 24, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>„Więcej ▾”: rzadsze czynności w menu, każda z nazwą, zamiast rzędu ikonek bez podpisów.</summary>
    public static Button More(Action<Control> open)
    {
        var b = Small(L.T("Więcej ▾"));
        b.Click += (_, _) => open(b);
        return b;
    }

    /// <summary>Niedostępna opcja jest szara i mówi, dlaczego.</summary>
    public static void Enable(Control c, bool on, string reason)
    {
        c.IsEnabled = on;
        ToolTip.SetShowOnDisabled(c, true);
        // Zwykły dymek opcji wraca, gdy znowu działa.
        if (!on)
        {
            if (ToolTip.GetTip(c) is not Reason) c.Tag = ToolTip.GetTip(c);
            ToolTip.SetTip(c, new Reason { Text = reason, TextWrapping = TextWrapping.Wrap });
        }
        else if (ToolTip.GetTip(c) is Reason) ToolTip.SetTip(c, c.Tag);
    }

    sealed class Reason : TextBlock;

    /// <summary>Kopiowanie do schowka; skutek widać na samym przycisku.</summary>
    public static Button CopyButton(Func<string> text, string? label = null)
    {
        string copy = label ?? L.T("Kopiuj"), copied = L.T("Skopiowano");
        var button = Steady.Captions(new Button { Content = copy }, copy, copied);
        button.Click += async (_, _) =>
        {
            await CopyAsync(TopLevel.GetTopLevel(button), text());
            button.Content = copied;
            DispatcherTimer.RunOnce(() => button.Content = copy, TimeSpan.FromSeconds(2));
        };
        return button;
    }

    public static async Task CopyAsync(TopLevel? window, string text)
    {
        if (window?.Clipboard is { } clip) await clip.SetTextAsync(text);
    }

    /// <summary>Hasło da się zapamiętać: w bazie hostów z hasłem głównym albo w pęku kluczy (potrzebny secret-tool).</summary>
    public static bool CanRemember(bool secretTool) => secretTool || App.Hosts?.IsEncrypted == true;

    /// <summary>„Zapamiętaj” pod hasłem; bez secret-tool szare, a pod spodem powód i instalacja.</summary>
    public static CheckBox Remember(Window w, bool secretTool, out Control view)
    {
        var box = new CheckBox
        {
            Content = App.Hosts?.IsEncrypted == true ? L.T("Zapamiętaj w bazie hostów (zaszyfrowanej hasłem głównym)") : L.T("Zapamiętaj w pęku kluczy systemu"),
        };
        view = box;
        if (CanRemember(secretTool)) return box;
        box.IsEnabled = false;
        var note = new Notice(3);
        MissingPackage(note, w, L.T("Do zapamiętywania haseł potrzebny jest program secret-tool, a nie ma go w systemie."), SystemPackages.SecretTool, () =>
        {
            box.IsEnabled = true;
            note.Ok(L.T("Gotowe, hasło da się już zapamiętać."));
        });
        view = new StackPanel { Spacing = 6, Children = { box, note } };
        return box;
    }

    /// <summary>
    /// Brakuje programu: co przez to nie działa, polecenie instalacji i przyciski, które ją załatwiają (systemowe okno hasła
    /// albo polecenie do wklejenia w terminalu).
    /// </summary>
    public static void MissingPackage(Notice notice, Window w, string text, SystemPackage package, Action installed)
    {
        var names = package.Name(SystemPackages.Current);
        var hint = SystemPackages.Hint(package);
        var actions = new List<(string, Action)>();
        if (LinuxUpdates.CanInstallPackages) actions.Add((L.T("Zainstaluj"), Install));
        if (SystemPackages.Current != PackageFamily.Unknown) actions.Add((L.T("Kopiuj polecenie"), () => _ = CopyAsync(w, hint)));
        notice.Warn(text + " " + L.F("Zainstaluj go: {0}", hint), actions.ToArray());

        async void Install()
        {
            notice.Info(L.F("Instaluję {0}…", names));
            string? error;
            try { error = await LinuxUpdates.InstallPackagesAsync(names.Split(' ')); }
            catch (Exception ex) { error = ex.Message; }
            if (error == null) installed();
            else notice.Error(error, actions.ToArray());
        }
    }
}
