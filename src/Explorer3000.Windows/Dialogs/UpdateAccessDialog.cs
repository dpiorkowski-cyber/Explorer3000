using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    readonly TextBlock _error;
    readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
    readonly List<Button> _buttons = new();

    /// <summary>Dostęp sprawdzony i zapisany.</summary>
    public bool Saved { get; private set; }

    /// <summary>Ustawienia się zmieniły (zapisany albo usunięty dostęp).</summary>
    public bool Changed { get; private set; }

    public UpdateAccessDialog(AppConfig cfg) : base(L.T("Dostęp do wersji testowych"), 560)
    {
        _cfg = cfg;
        SizeToContent = SizeToContent.Height;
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
        var note = Add(L.T("To token z dostępem do całego konta. Bezpieczniejszy jest token „fine-grained” tylko do odczytu jednego repozytorium."));
        note.Foreground = Look.Warning;
        note.Visibility = Visibility.Collapsed;
        _token.PasswordChanged += (_, _) => note.Visibility = UpdateAccess.IsBroadToken(_token.Password) ? Visibility.Visible : Visibility.Collapsed;
        Reserve(note);
        _error = Add("");
        _error.MinHeight = 36; // potwierdzenie i błędy GitHuba: dwie linie

        var save = new Button { Content = L.T("Sprawdź i zapisz"), MinWidth = 100, IsDefault = true };
        save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        save.Foreground = Look.OnAccent;
        save.Click += async (_, _) => await RunAsync(L.T("Sprawdzanie dostępu na GitHubie…"), async (repo, token) =>
        {
            await UpdateAccess.CheckAndSaveAsync(_cfg, repo, token);
            Saved = true;
            return L.T($"Dostęp do {UpdateAccess.ConfiguredRepo(_cfg)} działa. Token jest zapisany.");
        });
        _buttons.Add(save);
        _footer.Children.Add(save);
        if (configured != null)
        {
            var remove = new Button { Content = L.T("Usuń dostęp"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
            remove.Click += async (_, _) => await RunAsync("", async (_, _) =>
            {
                await Task.Run(() => UpdateAccess.Remove(_cfg));
                return L.T("Dostęp usunięty. Program nie będzie sprawdzać wersji testowych z prywatnego repozytorium.");
            });
            _buttons.Add(remove);
            _footer.Children.Add(remove);
        }
        _footer.Children.Add(new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) });
        body.Children.Add(_footer);
        SetBody(body);
        Loaded += (_, _) => (configured == null ? (UIElement)_repo : _token).Focus();
    }

    /// <param name="work">Zwraca potwierdzenie. Zostaje w oknie do „Zamknij”: samo zniknięcie okna nie mówiło, czy się udało.</param>
    async Task RunAsync(string status, Func<string, string, Task<string>> work)
    {
        foreach (var b in _buttons) b.IsEnabled = false;
        _error.Foreground = Look.Muted;
        _error.Text = status;
        try
        {
            var done = await work(_repo.Text, _token.Password);
            Changed = true;
            _repo.IsEnabled = _token.IsEnabled = _create.IsEnabled = false;
            _error.Foreground = Look.Ok;
            _error.FontWeight = FontWeights.SemiBold;
            _error.Text = done;
            _footer.Children.Clear();
            var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsDefault = true, IsCancel = true };
            _footer.Children.Add(close);
            close.Focus();
        }
        catch (Exception ex)
        {
            _error.Foreground = Look.Error;
            _error.Text = ex.Message;
            foreach (var b in _buttons) b.IsEnabled = true;
        }
    }
}
