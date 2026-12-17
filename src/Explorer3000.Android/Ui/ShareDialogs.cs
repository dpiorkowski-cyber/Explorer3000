using Android.Content.PM;
using Android.OS;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Android.Services;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Okna udostępniania folderu z telefonu (FTPS z Core): nowe / edycja, szczegóły z adresami i odciskiem certyfikatu,
/// uruchomienie i zatrzymanie. Pola i sprawdzanie jak w oknie desktopu (<see cref="ShareEdit"/>).
/// </summary>
public static class ShareDialogs
{
    /// <summary>Nowe udostępnienie folderu <paramref name="path"/> albo edycja. Po zapisie uruchamia je (od nowa). True - zapisano.</summary>
    public static async Task<bool> EditAsync(SharedFolder? existing, string? path = null)
    {
        var s = existing?.Clone() ?? new SharedFolder
        {
            Name = ShareEdit.DefaultName(path ?? ""),
            Path = path ?? "",
            Protocol = ShareProtocol.Ftps,
            User = "explorer",
        };
        bool hadPassword = existing != null && await Task.Run(() => ShareManager.Password(existing)) != null;

        var name = new TextBox { Text = s.Name };
        var login = new ComboBox
        {
            ItemsSource = new[] { L.T("Użytkownik i hasło"), L.T("Gość bez hasła (tylko odczyt)") },
            SelectedIndex = s.Login == ShareLogin.Guest ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var user = new TextBox { Text = s.User };
        var password = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = hadPassword ? L.T("zapisane - zostaw puste, żeby nie zmieniać") : "",
        };
        var readOnly = new CheckBox { Content = L.T("Tylko do odczytu"), IsChecked = s.ReadOnly };
        var port = new TextBox { Text = s.EffectivePort.ToString() };

        var form = new StackPanel { Spacing = 6 };
        TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Avalonia.Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        form.Children.Add(new TextBlock { Text = s.Path, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(Dialogs.Text(L.T("Serwer FTPS w sieci Wi-Fi: na komputerze FileZilla, WinSCP albo Explorer3000 (Hosty). Działa, dopóki go nie zatrzymasz (powiadomienie).")));
        form.Children.Add(Caption(L.T("Nazwa")));
        form.Children.Add(name);
        form.Children.Add(Caption(L.T("Logowanie")));
        form.Children.Add(login);
        var userCaption = Caption(L.T("Użytkownik"));
        var passwordCaption = Caption(L.T("Hasło"));
        form.Children.Add(userCaption);
        form.Children.Add(user);
        form.Children.Add(passwordCaption);
        form.Children.Add(password);
        form.Children.Add(readOnly);
        form.Children.Add(Caption(L.T("Port")));
        form.Children.Add(port);

        void ShowLogin()
        {
            bool guest = login.SelectedIndex == 1;
            userCaption.IsVisible = user.IsVisible = passwordCaption.IsVisible = password.IsVisible = !guest;
            readOnly.IsEnabled = !guest;
            if (guest) readOnly.IsChecked = true;
        }
        ShowLogin();
        login.SelectionChanged += (_, _) => ShowLogin();

        SharedFolder Read()
        {
            var r = s.Clone();
            r.Name = (name.Text ?? "").Trim();
            r.Login = login.SelectedIndex == 1 ? ShareLogin.Guest : ShareLogin.Password;
            r.User = (user.Text ?? "").Trim();
            r.ReadOnly = r.Login == ShareLogin.Guest || readOnly.IsChecked == true;
            r.Port = int.TryParse(port.Text, out var p) ? (p == SharedFolder.DefaultPort(ShareProtocol.Ftps) ? 0 : p) : -1;
            return r;
        }

        string? Validate(int _)
        {
            var r = Read();
            if (r.Port < 0) return L.T("Port to liczba od 1024 do 65535.");
            if (ShareEdit.Validate(r, PhoneShares.All.Where(o => o.Id != r.Id)) is { } error) return error;
            if (r.Login == ShareLogin.Password && string.IsNullOrEmpty(password.Text) && !hadPassword) return L.T("Podaj hasło.");
            return null;
        }

        int choice = await Dialogs.ShowAsync(existing == null ? L.T("Udostępnij folder") : L.T("Udostępnienie"), form,
            new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(existing == null ? L.T("Udostępnij") : L.T("Zapisz"), true) }, Validate);
        if (choice != 1) return false;

        var saved = Read();
        bool wasRunning = existing != null && ShareManager.IsRunning(existing.Id);
        try
        {
            if (saved.Login == ShareLogin.Password && !string.IsNullOrEmpty(password.Text))
            {
                var pass = password.Text;
                await Task.Run(() => ShareManager.SetPassword(saved, pass));
            }
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(L.T("Nie udało się zapisać hasła"), ex.Message);
            return false;
        }
        PhoneShares.Save(saved);
        if (existing == null || wasRunning) await StartAsync(saved, showDetails: existing == null);
        return true;
    }

    /// <summary>Wynik okna szczegółów zamkniętego z kodu - stan się zmienił, okno pokazuje się od nowa.</summary>
    const int Stale = -2;

    /// <summary>Dotknięcie udostępnienia na liście: szczegóły i czynności.</summary>
    public static async Task DetailsAsync(SharedFolder share)
    {
        while (true)
        {
            var st = ShareManager.Status(share.Id);
            bool running = st.State == ShareState.Running;
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock { Text = share.Path, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(Dialogs.Text(L.T($"FTPS, port {share.EffectivePort} - {ShareEdit.AccessText(share)}")));
            body.Children.Add(new TextBlock { Text = ShareEdit.StateText(st), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (running)
            {
                var addresses = await Task.Run(() => ShareManager.Addresses(share));
                body.Children.Add(Dialogs.Text(addresses.Count > 0
                    ? L.T("Adres na komputerze (ta sama sieć Wi-Fi):")
                    : L.T("Telefon nie ma adresu w sieci lokalnej - połącz go z Wi-Fi.")));
                foreach (var a in addresses)
                    body.Children.Add(new SelectableTextBlock { Text = a, FontSize = 18, FontWeight = FontWeight.SemiBold });
                if (ShareCertificate.CurrentFingerprint is { } fp)
                {
                    body.Children.Add(Dialogs.Text(L.T("Program na komputerze pokaże certyfikat bez zaufania - sprawdź, czy odcisk SHA-256 jest ten sam:")));
                    body.Children.Add(new SelectableTextBlock { Text = fp, FontSize = 11, FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.Wrap });
                }
            }
            var shown = ShareEdit.StateText(st);
            var dialog = Dialogs.ShowAsync(share.Name, body, new[]
            {
                new Dialogs.Choice(L.T("Zamknij")),
                new Dialogs.Choice(L.T("Usuń")),
                new Dialogs.Choice(L.T("Edytuj…")),
                new Dialogs.Choice(running ? L.T("Zatrzymaj") : L.T("Uruchom"), true),
            }, out var close);
            // Stan zmieniony poza oknem („Zatrzymaj” w powiadomieniu, połączenie z komputera): okno od nowa z aktualnym stanem.
            void Refresh()
            {
                if (ShareEdit.StateText(ShareManager.Status(share.Id)) != shown) close(Stale);
            }
            PhoneShares.Changed += Refresh;
            int r;
            try { r = await dialog; }
            finally { PhoneShares.Changed -= Refresh; }
            switch (r)
            {
                case Stale:
                    continue;
                case 1:
                    if (await Dialogs.ConfirmAsync(L.T("Usunąć udostępnienie?"),
                            L.T($"„{share.Name}” zniknie z listy, a serwer się zatrzyma. Folder i pliki zostają."), L.T("Usuń")))
                    {
                        await PhoneShares.RemoveAsync(share);
                        return;
                    }
                    continue;
                case 2:
                    await EditAsync(share);
                    share = PhoneShares.Find(share.Id) ?? share;
                    continue;
                case 3:
                    // Według stanu z tej chwili, nie z chwili otwarcia okna.
                    if (ShareManager.Status(share.Id).State == ShareState.Running) await ShareManager.StopAsync(share);
                    else await StartAsync(share, showDetails: false);
                    continue;
                default:
                    return;
            }
        }
    }

    /// <summary>Start serwera; błąd w oknie. Najpierw prośba o powiadomienia (Android 13+), bez nich usługa działa bez paska.</summary>
    static async Task StartAsync(SharedFolder share, bool showDetails)
    {
        AskNotifications();
        try
        {
            await ShareManager.StartAsync(share);
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(L.T("Nie udało się uruchomić udostępnienia"), ex.Message);
            return;
        }
        if (showDetails) await DetailsAsync(share);
    }

    static bool _asked;

    static void AskNotifications()
    {
        if (_asked || !OperatingSystem.IsAndroidVersionAtLeast(33) || MainActivity.Current is not { } activity) return;
        _asked = true;
        if (activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            activity.RequestPermissions(new[] { global::Android.Manifest.Permission.PostNotifications }, 2);
    }
}
