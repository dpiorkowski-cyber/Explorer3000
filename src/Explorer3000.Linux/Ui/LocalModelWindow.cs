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
/// Który lokalny model dopisuje zdania do raportu z Porządków: adres serwera i lista modeli z niego, bez wpisywania nazw. Ignorowane są szare,
/// na dole i nie da się ich wybrać. Gdy serwer nie odpowiada, dotychczasowy wybór zostaje.
/// </summary>
sealed class LocalModelWindow : DialogWindow
{
    readonly CheckBox _enabled = new() { Content = L.T("Używaj lokalnego modelu w Porządkach") };
    readonly TextBox _server = new() { PlaceholderText = "http://localhost:13305/v1" };
    readonly TextBlock _where = Steady.Lines(Look.Text("", 12), 2);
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

    LocalModelWindow() : base(L.T("Ustawienia lokalnego modelu"), 560)
    {
        StatusLines = 3;
        var options = App.Config.LocalModel;
        _enabled.IsChecked = options.Enabled;
        _server.Text = options.Server;
        _chosen = options.Model;
        _ignored = [.. options.Ignored];

        Body.Children.Add(Look.Text(L.T("Model językowy na Twoim komputerze (Lemonade, Ollama, LM Studio, llama.cpp) może dopisać po jednym zdaniu do propozycji w raporcie z Porządków. Pyta go przycisk „Dopytaj model”. Dostaje liczby z raportu oraz nazwy i ścieżki największych folderów i plików, nigdy treść. O plikach decydujesz tylko Ty."), 13));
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
        _where.Text = "";
        _details.Children.Add(_where);
        _details.Children.Add(Look.Text(L.T("Model"), 13));
        _details.Children.Add(Look.Framed(new ScrollViewer { Content = _list, Height = 200 }, new Thickness(8, 6)));
        Body.Children.Add(_details);
        Status.Clear();

        _enabled.IsCheckedChanged += (_, _) => EnabledChanged();
        _server.TextChanged += (_, _) =>
        {
            _typed.Stop();
            if (On) _typed.Start();
        };
        _typed.Tick += (_, _) => _ = LoadAsync();
        Closed += (_, _) =>
        {
            _typed.Stop();
            _closing.Cancel();
        };
        EnabledChanged();
    }

    bool On => _enabled.IsChecked == true;

    void EnabledChanged()
    {
        // Wyłączone: opcje widać na szaro, żeby było wiadomo, co da się tu wybrać.
        _details.IsEnabled = On;
        if (!On)
        {
            _asked++; // odpowiedź serwera, o którą pytano przed chwilą, już nic nie zmieni
            _typed.Stop();
            _models = null;
            ShowList();
            return;
        }
        if (string.IsNullOrWhiteSpace(_server.Text)) _ = FindAsync();
        else _ = LoadAsync();
    }

    async Task FindAsync()
    {
        Say(L.T("Szukam serwera na tym komputerze…"));
        LocalModelServer? found;
        try { found = await LocalModelServer.FindAsync(_closing.Token); }
        catch (OperationCanceledException) { return; }
        if (!On) return; // w międzyczasie odznaczone
        if (found == null) Status.Warn(L.T("Na tym komputerze nie odpowiada żaden serwer modeli. Uruchom go albo wpisz jego adres."), (L.T("Szukaj jeszcze raz"), () => _ = FindAsync()));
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

    void Say(string text) => Status.Info(text);

    void ShowList(string? error = null)
    {
        _list.Children.Clear(); // układ: lista w polu o stałej wysokości
        foreach (var row in LocalModelChoice.Rows(_models ?? [], _ignored)) _list.Children.Add(Row(row));
        if (_list.Children.Count == 0) _list.Children.Add(Look.Text(On ? L.T("Nie ma żadnego modelu do wyboru.") : L.T("Zaznacz „Używaj lokalnego modelu w Porządkach”, żeby wybrać serwer i model."), 13, muted: true));
        var text = string.Join('\n', new[] { error == null ? null : SystemMessages.Explain(error), On ? LocalModelChoice.Warning(_chosen, _models) : null }.Where(l => l != null));
        if (text.Length == 0) Status.Clear();
        else if (error != null) Status.Warn(text, (L.T("Spróbuj ponownie"), () => _ = LoadAsync()));
        else Status.Warn(text);
    }

    Control Row(LocalModelRow row)
    {
        var name = PathUtil.Printable(row.Id) + (row.Loaded == true ? L.T(" (wczytany)") : "");
        // Cała nazwa, w dwóch liniach: warianty jednego modelu różnią się dopiero końcówką. Dłuższa jest też w dymku.
        var choose = new RadioButton { GroupName = "model", HorizontalAlignment = HorizontalAlignment.Stretch, IsChecked = row.Id == _chosen, Content = Steady.Lines(new TextBlock { Text = name }, 2) };
        Pieces.Enable(choose, row.CanChoose, L.T("Ten model jest na liście ignorowanych. Kliknij „Przywróć”, żeby dało się go wybrać."));
        AutomationProperties.SetName(choose, name);
        choose.IsCheckedChanged += (_, _) =>
        {
            if (choose.IsChecked != true || _chosen == row.Id) return;
            _chosen = row.Id;
            ShowList();
        };
        var ignore = Steady.Captions(new Button { Content = row.IsIgnored ? L.T("Przywróć") : L.T("Ignoruj"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
            L.T("Przywróć"), L.T("Ignoruj"));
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
