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
    readonly Button _save, _cancel;
    readonly Button? _remove;
    bool _done;

    /// <summary>Dostęp sprawdzony i zapisany.</summary>
    public bool Saved { get; private set; }

    /// <summary>Ustawienia się zmieniły (zapisany albo usunięty dostęp).</summary>
    public bool Changed { get; private set; }

    public UpdateAccessWindow(AppConfig cfg) : base(L.T("Dostęp do wersji testowych"), 560)
    {
        _cfg = cfg;
        StatusLines = 3;
        Status.Clear(); // ostrzeżenie o tokenie, postęp, błąd GitHuba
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
        _token.TextChanged += (_, _) => ShowWarning();

        _save = AddButton(L.T("Sprawdź i zapisz"), Save, primary: true);
        if (configured != null) _remove = AddButton(L.T("Usuń dostęp"), Remove);
        _cancel = Steady.Captions(AddButton(L.T("Anuluj"), () => Close(_done)), L.T("Anuluj"), L.T("Zamknij"));
        Opened += (_, _) => (configured == null ? _repo : _token).Focus();
    }

    void ShowWarning()
    {
        if (_done) return;
        if (UpdateAccess.IsBroadToken(_token.Text))
            Status.Warn(L.T("To token z dostępem do całego konta. Bezpieczniejszy jest token „fine-grained” tylko do odczytu jednego repozytorium: przycisk „Utwórz token na GitHubie…”."));
        else Status.Clear();
    }

    async void Save() => await RunAsync(L.T("Sprawdzanie dostępu na GitHubie…"), async (repo, token) =>
    {
        await UpdateAccess.CheckAndSaveAsync(_cfg, repo, token);
        Saved = true;
        return L.T($"Dostęp do {UpdateAccess.ConfiguredRepo(_cfg)} działa. Token jest zapisany.");
    }, Save);

    async void Remove()
    {
        if (!await Dialogs.Confirm(this, L.T("Dostęp do wersji testowych"),
                L.T("Usunąć dostęp?\n\nZapisany token zniknie z magazynu haseł, a program przestanie sprawdzać wersje testowe. Token na GitHubie zostaje."),
                L.T("Usuń dostęp"), L.T("Anuluj")))
            return;
        await RunAsync("", async (_, _) =>
        {
            await Task.Run(() => UpdateAccess.Remove(_cfg));
            return L.T("Dostęp usunięty. Program nie będzie sprawdzać wersji testowych z prywatnego repozytorium.");
        }, Remove);
    }

    void Lock(bool on, string reason)
    {
        Pieces.Enable(_save, !on, reason);
        if (_remove != null) Pieces.Enable(_remove, !on, reason);
    }

    /// <param name="work">Zwraca potwierdzenie. Zostaje w oknie do „Zamknij”: samo zniknięcie okna nie mówiło, czy się udało.</param>
    async Task RunAsync(string status, Func<string, string, Task<string>> work, Action again)
    {
        Lock(true, L.T("Trwa sprawdzanie."));
        if (status.Length > 0) Status.Info(status);
        try
        {
            var done = await work(_repo.Text ?? "", _token.Text ?? "");
            Changed = true;
            _done = true;
            Lock(true, L.T("Zrobione. Zamknij okno."));
            _repo.IsEnabled = _token.IsEnabled = _create.IsEnabled = false;
            Status.Ok(done);
            _cancel.Content = L.T("Zamknij");
            _cancel.Focus();
        }
        catch (Exception ex)
        {
            Lock(false, "");
            Status.Error(ex.Message, (L.T("Spróbuj ponownie"), again));
        }
    }
}
