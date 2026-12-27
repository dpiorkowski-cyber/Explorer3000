using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Który lokalny model daje podpowiedzi: adres serwera i lista modeli z niego, bez wpisywania nazw. Ignorowane są szare,
/// na dole i nie da się ich wybrać. Gdy serwer nie odpowiada, dotychczasowy wybór zostaje.
/// </summary>
sealed class LocalModelWindow : DialogWindow
{
    readonly CheckBox _enabled = new() { Content = L.T("Podpowiedzi lokalnego modelu") };
    readonly TextBox _server = new() { PlaceholderText = "http://localhost:13305/v1" };
    readonly TextBlock _where = Look.Text("", 12), _warning = Look.Text("", 13);
    readonly StackPanel _list = new() { Spacing = 2 };
    readonly StackPanel _details = new() { Spacing = 10 };
    readonly HashSet<string> _ignored;
    readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly CancellationTokenSource _closing = new();
    IReadOnlyList<LocalModel>? _models;
    string _chosen;
    int _asked;

    /// <returns>True, gdy zapisano ustawienia.</returns>
    public static async Task<bool> EditAsync(Window owner)
    {
        var window = new LocalModelWindow();
        bool saved = false;
        window.AddButton(L.T("Anuluj"), () => window.Close(false));
        window.AddButton(L.T("Zapisz"), () =>
        {
            window.Save();
            saved = true;
            window.Close(true);
        }, primary: true);
        await window.ShowOverAsync(owner);
        return saved;
    }

    LocalModelWindow() : base(L.T("Podpowiedzi lokalnego modelu"), 560)
    {
        var options = App.Config.LocalModel;
        _enabled.IsChecked = options.Enabled;
        _server.Text = options.Server;
        _chosen = options.Model;
        _ignored = [.. options.Ignored];

        Body.Children.Add(Look.Text(L.T("Model językowy na Twoim komputerze (Lemonade, Ollama, LM Studio, llama.cpp) może podpowiadać w Porządkach, co zostawić, przenieść albo usunąć. Dostaje nazwy i ścieżki plików, rozmiary i daty, nigdy treść. Tylko podpowiada: nic nie dzieje się bez Twojej decyzji."), 13));
        Body.Children.Add(_enabled);

        AutomationProperties.SetName(_server, L.T("Adres serwera modeli"));
        var find = Look.Button(L.T("Znajdź"), () => _ = FindAsync(), L.T("Szuka serwera modeli na zwykłych portach tego komputera"));
        find.Margin = new Thickness(8, 0, 0, 0);
        var address = new DockPanel();
        DockPanel.SetDock(find, Dock.Right);
        address.Children.Add(find);
        address.Children.Add(_server);
        _details.Children.Add(Look.Text(L.T("Adres serwera modeli"), 13));
        _details.Children.Add(address);
        _where.Foreground = Look.Warning;
        _details.Children.Add(_where);
        _details.Children.Add(Look.Text(L.T("Model"), 13));
        _details.Children.Add(Look.Framed(new ScrollViewer { Content = _list, Height = 200 }, new Thickness(8, 6)));
        _details.Children.Add(_warning);
        Body.Children.Add(_details);
        _warning.MinHeight = 36; // dwie linie
        Reserve(_details, _where, _warning);

        _enabled.IsCheckedChanged += (_, _) => EnabledChanged();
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

    void EnabledChanged()
    {
        _details.IsVisible = _enabled.IsChecked == true;
        if (!_details.IsVisible) return;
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
        _where.IsVisible = _where.Text.Length > 0;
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
        _warning.IsVisible = true;
    }

    void ShowList(string? error = null)
    {
        _list.Children.Clear();
        foreach (var row in LocalModelChoice.Rows(_models ?? [], _ignored)) _list.Children.Add(Row(row));
        var lines = new[] { error, LocalModelChoice.Warning(_chosen, _models) }.Where(l => l != null);
        _warning.Text = string.Join('\n', lines);
        _warning.IsVisible = _warning.Text.Length > 0;
    }

    Control Row(LocalModelRow row)
    {
        var name = PathUtil.Printable(row.Id) + (row.Loaded == true ? L.T(" (wczytany)") : "");
        // Cała nazwa, w kilku liniach: warianty jednego modelu różnią się dopiero końcówką.
        var choose = new RadioButton { GroupName = "model", IsEnabled = row.CanChoose, IsChecked = row.Id == _chosen, Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap } };
        AutomationProperties.SetName(choose, name);
        choose.IsCheckedChanged += (_, _) =>
        {
            if (choose.IsChecked != true || _chosen == row.Id) return;
            _chosen = row.Id;
            ShowList();
        };
        var ignore = new Button { Content = row.IsIgnored ? L.T("Przywróć") : L.T("Ignoruj"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(ignore, row.IsIgnored ? L.T($"Przywróć {row.Id}") : L.T($"Ignoruj {row.Id}"));
        ignore.Click += (_, _) =>
        {
            if (!_ignored.Remove(row.Id)) _ignored.Add(row.Id);
            if (_ignored.Contains(_chosen)) _chosen = "";
            ShowList();
        };
        var line = new DockPanel();
        DockPanel.SetDock(ignore, Dock.Right);
        line.Children.Add(ignore);
        line.Children.Add(choose);
        return line;
    }

    void Save()
    {
        var options = App.Config.LocalModel;
        options.Enabled = _enabled.IsChecked == true;
        options.Server = LocalModelServer.At(_server.Text)?.Address ?? _server.Text?.Trim() ?? "";
        options.Model = _chosen;
        options.Ignored = [.. _ignored.Order(StringComparer.Ordinal)];
        App.Ops.Save();
    }
}
