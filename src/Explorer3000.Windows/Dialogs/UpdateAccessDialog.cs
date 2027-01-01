using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Dostęp do wersji testowych…”: prywatne repozytorium GitHuba i token tylko do odczytu. Przed zapisem sprawdza je na
/// GitHubie. Token idzie do Menedżera poświadczeń, nigdy do pliku ustawień.
/// </summary>
public sealed class UpdateAccessDialog : DialogBase
{
    readonly AppConfig _cfg;
    readonly TextBox _repo = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly PasswordBox _token = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly Button _create = new() { Content = L.T("Utwórz token na GitHubie…"), Margin = new Thickness(0, 10, 0, 0) };
    readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
    readonly Button _save, _cancel;
    readonly Button? _remove;
    bool _done;

    /// <summary>Dostęp sprawdzony i zapisany.</summary>
    public bool Saved { get; private set; }

    /// <summary>Ustawienia się zmieniły (zapisany albo usunięty dostęp).</summary>
    public bool Changed { get; private set; }

    public UpdateAccessDialog(AppConfig cfg) : base(L.T("Dostęp do wersji testowych"), 560)
    {
        _cfg = cfg;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        Status.Clear(); // ostrzeżenie o tokenie, postęp, błąd GitHuba
        var configured = UpdateAccess.ConfiguredRepo(cfg);
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        TextBlock Add(string text, bool secondary = false, bool bold = false, double top = 8)
        {
            var t = Label(text, secondary, secondary ? 12 : 13);
            if (bold) t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(0, top, 0, 0);
            body.Children.Add(t);
            return t;
        }

        Add(L.T("Wersje testowe są w prywatnym repozytorium na GitHubie, więc potrzebny jest jego adres i token osoby, która ma do niego dostęp. Zwykłe aktualizacje działają bez tego."));
        Add(L.T("Repozytorium"), bold: true, top: 14);
        _repo.Text = configured ?? "";
        body.Children.Add(_repo);
        if (configured == null) Add(L.T("właściciel/repozytorium"), secondary: true, top: 2);
        Add(L.T("Token GitHuba"), bold: true, top: 14);
        body.Children.Add(_token);
        if (configured != null) Add(L.T("Zostaw puste, żeby nie zmieniać zapisanego tokenu"), secondary: true, top: 2);

        _create.Click += (_, _) => UpdateService.OpenReleasePage(UpdateAccess.NewTokenUrl);
        body.Children.Add(_create);
        Add(L.T("Na stronie GitHuba wybierz „Only select repositories” i tylko to repozytorium. Uprawnienie „Contents: Read-only” jest już ustawione."), secondary: true);
        Add(L.T("Token trafia do magazynu haseł systemu, nie do pliku ustawień. Program wysyła go tylko do api.github.com."), secondary: true);
        _token.PasswordChanged += (_, _) => ShowWarning();

        _save = new Button { Content = L.T("Sprawdź i zapisz"), MinWidth = 100, IsDefault = true };
        _save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _save.Foreground = Look.OnAccent;
        _save.Click += (_, _) => Save();
        _footer.Children.Add(_save);
        if (configured != null)
        {
            _remove = new Button { Content = L.T("Usuń dostęp"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
            _remove.Click += (_, _) => Remove();
            _footer.Children.Add(_remove);
        }
        _cancel = Steady.Captions(new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) },
            L.T("Anuluj"), L.T("Zamknij"));
        _footer.Children.Add(_cancel);
        body.Children.Add(_footer);
        SetBody(body);
        Loaded += (_, _) => (configured == null ? (UIElement)_repo : _token).Focus();
    }

    void ShowWarning()
    {
        if (_done) return;
        if (UpdateAccess.IsBroadToken(_token.Password))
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
        if (!Pieces.Confirm(this, L.T("Dostęp do wersji testowych"),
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
            var done = await work(_repo.Text, _token.Password);
            Changed = true;
            _done = true;
            Lock(true, L.T("Zrobione. Zamknij okno."));
            _repo.IsEnabled = _token.IsEnabled = _create.IsEnabled = false;
            Status.Ok(done);
            _cancel.Content = L.T("Zamknij");
            _cancel.IsDefault = true;
            _cancel.Focus();
        }
        catch (Exception ex)
        {
            Lock(false, "");
            Status.Error(ex.Message, (L.T("Spróbuj ponownie"), again));
        }
    }
}
