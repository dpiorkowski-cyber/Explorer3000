using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Który lokalny model daje podpowiedzi: adres serwera i lista modeli z niego, bez wpisywania nazw. Ignorowane są szare,
/// na dole i nie da się ich wybrać. Gdy serwer nie odpowiada, dotychczasowy wybór zostaje.
/// </summary>
sealed class LocalModelDialog : DialogBase
{
    readonly CheckBox _enabled = new() { Content = L.T("Podpowiedzi lokalnego modelu"), Margin = new Thickness(0, 10, 0, 10) };
    readonly TextBox _server = new();
    readonly TextBlock _where = Label("", size: 12), _warning = Label("", size: 13);
    readonly StackPanel _list = new() { Margin = new Thickness(8, 6, 8, 6) };
    readonly StackPanel _details = new();
    readonly HashSet<string> _ignored;
    readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly CancellationTokenSource _closing = new();
    IReadOnlyList<LocalModel>? _models;
    string _chosen;
    int _asked;

    /// <returns>True, gdy zapisano ustawienia.</returns>
    public static bool Edit(Window owner)
    {
        var dialog = new LocalModelDialog { Owner = owner };
        if (dialog.ShowDialog() != true) return false;
        dialog.Save();
        return true;
    }

    LocalModelDialog() : base(L.T("Podpowiedzi lokalnego modelu"), 580)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var options = App.Config.LocalModel;
        _enabled.IsChecked = options.Enabled;
        _server.Text = options.Server;
        _chosen = options.Model;
        _ignored = [.. options.Ignored];

        AutomationProperties.SetName(_server, L.T("Adres serwera modeli"));
        var find = new Button { Content = L.T("Znajdź"), Margin = new Thickness(8, 0, 0, 0), ToolTip = L.T("Szuka serwera modeli na zwykłych portach tego komputera") };
        find.Click += (_, _) => _ = FindAsync();
        DockPanel.SetDock(find, Dock.Right);
        _where.Foreground = Look.Warning;
        _where.Margin = new Thickness(0, 6, 0, 0);
        _warning.Margin = new Thickness(0, 8, 0, 0);
        var model = Label(L.T("Model"), size: 13);
        model.Margin = new Thickness(0, 10, 0, 4);
        var address = Label(L.T("Adres serwera modeli"), size: 13);
        address.Margin = new Thickness(0, 0, 0, 4);
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = new ScrollViewer { Content = _list, Height = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        foreach (var c in new UIElement[] { address, new DockPanel { Children = { find, _server } }, _where, model, frame, _warning }) _details.Children.Add(c);

        _warning.MinHeight = 36; // dwie linie
        Reserve(_details, _where, _warning);
        var save = new Button { Content = L.T("Zapisz"), MinWidth = 90, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        save.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, IsCancel = true };
        SetBody(new StackPanel
        {
            Margin = new Thickness(20, 4, 20, 20),
            Children =
            {
                Label(L.T("Model językowy na Twoim komputerze (Lemonade, Ollama, LM Studio, llama.cpp) może podpowiadać w Porządkach, co zostawić, przenieść albo usunąć. Dostaje nazwy i ścieżki plików, rozmiary i daty, nigdy treść. Tylko podpowiada: nic nie dzieje się bez Twojej decyzji."), size: 13),
                _enabled, _details,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { save, cancel } },
            },
        });

        _enabled.Checked += (_, _) => EnabledChanged();
        _enabled.Unchecked += (_, _) => EnabledChanged();
        _server.TextChanged += (_, _) =>
        {
            _typed.Stop();
            _typed.Start();
        };
        _typed.Tick += (_, _) => _ = LoadAsync();
        Closed += (_, _) =>
        {
            _typed.Stop();
            _closing.Cancel();
        };
        EnabledChanged();
    }

    static Visibility If(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    void EnabledChanged()
    {
        bool enabled = _enabled.IsChecked == true;
        _details.Visibility = If(enabled);
        if (!enabled) return;
        if (string.IsNullOrWhiteSpace(_server.Text)) _ = FindAsync();
        else _ = LoadAsync();
    }

    async Task FindAsync()
    {
        Say(L.T("Szukam serwera na tym komputerze…"));
        LocalModelServer? found;
        try { found = await LocalModelServer.FindAsync(_closing.Token); }
        catch (OperationCanceledException) { return; }
        if (found == null) Say(L.T("Na tym komputerze nie odpowiada żaden serwer modeli. Uruchom go albo wpisz jego adres."));
        else if (_server.Text == found.Address) await LoadAsync();
        else _server.Text = found.Address; // lista wczyta się po zmianie tekstu
    }

    async Task LoadAsync()
    {
        _typed.Stop();
        int asked = ++_asked;
        _models = null;
        var server = LocalModelServer.At(_server.Text);
        _where.Text = server is { IsThisComputer: false } ? L.T("To adres innego komputera: nazwy i ścieżki plików będą do niego wysyłane.") : "";
        _where.Visibility = If(_where.Text.Length > 0);
        if (server == null)
        {
            ShowList(string.IsNullOrWhiteSpace(_server.Text) ? null : L.T("To nie jest adres serwera."));
            return;
        }
        Say(L.T("Pytam serwer o modele…"));
        string? error = null;
        IReadOnlyList<LocalModel>? models = null;
        try { models = await server.ListAsync(_closing.Token); }
        catch (OperationCanceledException) { return; }
        catch (IOException ex) { error = ex.Message; }
        if (asked != _asked) return; // w międzyczasie wpisano inny adres
        _models = models;
        ShowList(error);
    }

    void Say(string text)
    {
        _warning.Text = text;
        _warning.Visibility = Visibility.Visible;
    }

    void ShowList(string? error = null)
    {
        _list.Children.Clear();
        foreach (var row in LocalModelChoice.Rows(_models ?? [], _ignored)) _list.Children.Add(Row(row));
        var lines = new[] { error, LocalModelChoice.Warning(_chosen, _models) }.Where(l => l != null);
        _warning.Text = string.Join('\n', lines);
        _warning.Visibility = If(_warning.Text.Length > 0);
    }

    DockPanel Row(LocalModelRow row)
    {
        var name = PathUtil.Printable(row.Id) + (row.Loaded == true ? L.T(" (wczytany)") : "");
        var choose = new RadioButton { GroupName = "model", IsEnabled = row.CanChoose, IsChecked = row.Id == _chosen, Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap } }; // warianty jednego modelu różnią się dopiero końcówką
        AutomationProperties.SetName(choose, name);
        choose.Checked += (_, _) =>
        {
            if (_chosen == row.Id) return;
            _chosen = row.Id;
            ShowList();
        };
        var ignore = new Button { Content = row.IsIgnored ? L.T("Przywróć") : L.T("Ignoruj"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(8, 1, 0, 1), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(ignore, row.IsIgnored ? L.T($"Przywróć {row.Id}") : L.T($"Ignoruj {row.Id}"));
        ignore.Click += (_, _) =>
        {
            if (!_ignored.Remove(row.Id)) _ignored.Add(row.Id);
            if (_ignored.Contains(_chosen)) _chosen = "";
            ShowList();
        };
        DockPanel.SetDock(ignore, Dock.Right);
        return new DockPanel { Children = { ignore, choose } };
    }

    void Save()
    {
        var options = App.Config.LocalModel;
        options.Enabled = _enabled.IsChecked == true;
        options.Server = LocalModelServer.At(_server.Text)?.Address ?? _server.Text.Trim();
        options.Model = _chosen;
        options.Ignored = [.. _ignored.Order(StringComparer.Ordinal)];
        App.Ops.SaveConfig();
    }
}
