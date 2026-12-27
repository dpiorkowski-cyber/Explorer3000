using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Dostęp do wersji testowych…” (jak w wersji Windows): prywatne repozytorium GitHuba i token tylko do odczytu.
/// Przed zapisem sprawdza je na GitHubie. Token idzie do pęku kluczy systemu, nigdy do pliku ustawień.
/// </summary>
public sealed class UpdateAccessWindow : DialogWindow
{
    readonly AppConfig _cfg;
    readonly TextBox _repo = new() { PlaceholderText = L.T("właściciel/repozytorium") };
    readonly TextBox _token = new() { PasswordChar = '•' };
    readonly Button _create = new() { Content = L.T("Utwórz token na GitHubie…"), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _note = Look.Text("", 12);
    readonly TextBlock _error = Look.Text("", 13);
    readonly List<Button> _buttons = new();

    /// <summary>Dostęp sprawdzony i zapisany.</summary>
    public bool Saved { get; private set; }

    /// <summary>Ustawienia się zmieniły (zapisany albo usunięty dostęp).</summary>
    public bool Changed { get; private set; }

    public UpdateAccessWindow(AppConfig cfg) : base(L.T("Dostęp do wersji testowych"), 560)
    {
        _cfg = cfg;
        var configured = UpdateAccess.ConfiguredRepo(cfg);
        Body.Children.Add(Look.Text(L.T("Wersje testowe są w prywatnym repozytorium na GitHubie, więc potrzebny jest jego adres i token osoby, która ma do niego dostęp. Zwykłe aktualizacje działają bez tego."), 13));

        Body.Children.Add(Look.Text(L.T("Repozytorium"), 13, bold: true));
        _repo.Text = configured ?? "";
        Body.Children.Add(_repo);

        Body.Children.Add(Look.Text(L.T("Token GitHuba"), 13, bold: true));
        if (configured != null) _token.PlaceholderText = L.T("Zostaw puste, żeby nie zmieniać zapisanego tokenu");
        Body.Children.Add(_token);
        _create.Click += (_, _) => Desktop.OpenUrl(UpdateAccess.NewTokenUrl);
        Body.Children.Add(_create);
        Body.Children.Add(Look.Text(L.T("Na stronie GitHuba wybierz „Only select repositories” i tylko to repozytorium. Uprawnienie „Contents: Read-only” jest już ustawione."), 12, muted: true));
        Body.Children.Add(Look.Text(L.T("Token trafia do magazynu haseł systemu, nie do pliku ustawień. Program wysyła go tylko do api.github.com."), 12, muted: true));
        _note.Foreground = Look.Warning;
        _note.Text = L.T("To token z dostępem do całego konta. Bezpieczniejszy jest token „fine-grained” tylko do odczytu jednego repozytorium.");
        _note.IsVisible = false;
        Body.Children.Add(_note);
        Reserve(_note);
        _error.Foreground = Look.Error;
        _error.MinHeight = 36; // potwierdzenie i błędy GitHuba: dwie linie
        Body.Children.Add(_error);
        _token.TextChanged += (_, _) => _note.IsVisible = UpdateAccess.IsBroadToken(_token.Text);

        _buttons.Add(AddButton(L.T("Sprawdź i zapisz"), Save, primary: true));
        if (configured != null) _buttons.Add(AddButton(L.T("Usuń dostęp"), Remove));
        AddButton(L.T("Anuluj"), () => Close(false));
        Opened += (_, _) => (configured == null ? _repo : _token).Focus();
    }

    async void Save() => await RunAsync(L.T("Sprawdzanie dostępu na GitHubie…"), async (repo, token) =>
    {
        await UpdateAccess.CheckAndSaveAsync(_cfg, repo, token);
        Saved = true;
        return L.T($"Dostęp do {UpdateAccess.ConfiguredRepo(_cfg)} działa. Token jest zapisany.");
    });

    async void Remove() => await RunAsync("", async (_, _) =>
    {
        await Task.Run(() => UpdateAccess.Remove(_cfg));
        return L.T("Dostęp usunięty. Program nie będzie sprawdzać wersji testowych z prywatnego repozytorium.");
    });

    /// <param name="work">Zwraca potwierdzenie. Zostaje w oknie do „Zamknij”: samo zniknięcie okna nie mówiło, czy się udało.</param>
    async Task RunAsync(string status, Func<string, string, Task<string>> work)
    {
        foreach (var b in _buttons) b.IsEnabled = false;
        _error.Foreground = Look.Muted;
        _error.Text = status;
        try
        {
            var done = await work(_repo.Text ?? "", _token.Text ?? "");
            Changed = true;
            _repo.IsEnabled = _token.IsEnabled = _create.IsEnabled = false;
            _error.Foreground = Look.Ok;
            _error.FontWeight = FontWeight.SemiBold;
            _error.Text = done;
            Footer.Children.Clear();
            AddButton(L.T("Zamknij"), () => Close(true), primary: true).Focus();
        }
        catch (Exception ex)
        {
            _error.Foreground = Look.Error;
            _error.Text = ex.Message;
            foreach (var b in _buttons) b.IsEnabled = true;
        }
    }
}
