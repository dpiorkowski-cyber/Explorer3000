using Explorer3000.Android.Ui;
using Explorer3000.Services;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Ustawienia Explorer3000: pełna kopia programu w formacie desktopu (.e3kbak - serwery, zapamiętane hasła, klucze SSH,
/// config.json z udostępnieniami i synchronizacjami), zaszyfrowana hasłem kopii z Keystore. Przywracanie: import
/// serwerów (<see cref="Ui.HostImport"/>) i na życzenie ustawienia telefonu (wymaga ponownego uruchomienia programu).
/// Plik otworzy też Explorer3000 na komputerze.
/// </summary>
sealed class ProgramPart : IBackupPart
{
    public const string FileName = "explorer3000.e3kbak";

    public string Id => "program";
    public string Title => L.T("Ustawienia Explorer3000");
    public string Description => L.T("Serwery z hasłami i kluczami SSH, udostępnione foldery, synchronizacje - plik zaszyfrowany hasłem kopii.");
    public string[] ExportPermissions => Array.Empty<string>();
    public string[] RestorePermissions => Array.Empty<string>();
    public string[] Files => new[] { FileName };

    public string Export(BackupExportContext ctx)
    {
        var password = PhoneBackup.Password()
            ?? throw new InvalidOperationException(L.T("Brak hasła kopii - ustaw je w oknie kopii telefonu."));
        // Okno mogło już wczytać bazę; w tle (bez okna) wczytujemy ją sami. Zablokowanej hasłem głównym nie da się odczytać.
        var store = App.Hosts ?? HostsStore.Load();
        if (store.IsLocked) throw new InvalidOperationException(L.T("Baza serwerów jest zablokowana hasłem głównym."));
        var content = HostsVault.CollectFull(store, Remote.Secrets, allKeys: false);
        if (content.Config == null) HostsVault.AddProgram(content, PhoneConfig.Current, Remote.Secrets);
        File.WriteAllBytes(Path.Combine(ctx.Dir, FileName), HostsBundle.Encrypt(content, password));
        int hosts = store.Database.Hosts.Count;
        return L.T($"{hosts} {L.Pl(hosts, "serwer", "serwery", "serwerów")}, {content.Secrets.Count} {L.Pl(content.Secrets.Count, "hasło", "hasła", "haseł")}");
    }

    public async Task<string?> RestoreAsync(BackupRestoreContext ctx)
    {
        var path = Path.Combine(ctx.Dir, FileName);
        if (!File.Exists(path)) return L.T("W tej kopii nie ma ustawień programu.");
        bool hosts = await Ui.HostImport.ImportAsync(path,
            L.T("Kopia telefonu zawiera serwery Explorer3000. Zaimportować serwery, zapamiętane hasła i klucze SSH (te, które już są w telefonie, zostaną pominięte)?"));

        // Ustawienia telefonu (udostępnienia, synchronizacje) - osobno, bo zastępują obecne i wymagają ponownego uruchomienia.
        if (!await Dialogs.ConfirmAsync(L.T("Ustawienia telefonu"),
                L.T("Przywrócić też udostępnione foldery i synchronizacje z kopii? Obecne zostaną zastąpione (poprzedni plik zostaje obok jako kopia), a program trzeba będzie uruchomić ponownie."),
                L.T("Przywróć")))
            return hosts ? L.T("Serwery zaimportowane.") : null;

        string? error = null;
        int secrets = 0;
        var password = PhoneBackup.Password();
        while (true)
        {
            if (password == null)
            {
                var box = new Avalonia.Controls.TextBox { PasswordChar = '•' };
                Dialogs.FocusOnShow(box, 0);
                var body = new Avalonia.Controls.StackPanel { Spacing = 8 };
                body.Children.Add(Dialogs.Text(L.T("Hasło kopii (to samo, które podano przy imporcie serwerów).")));
                if (error != null) body.Children.Add(new Avalonia.Controls.TextBlock { Text = error, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
                body.Children.Add(box);
                int r = await Dialogs.ShowAsync(L.T("Zaszyfrowany plik"), body,
                    new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Dalej"), true) });
                if (r != 1) return hosts ? L.T("Serwery zaimportowane.") : null;
                password = box.Text ?? "";
            }
            try
            {
                var pw = password;
                secrets = await Task.Run(() =>
                {
                    var import = HostsImport.Read(path, pw);
                    return HostsVault.RestoreProgram(import.Content, Remote.Secrets);
                });
                break;
            }
            catch (WrongPasswordException)
            {
                error = L.T("Złe hasło. Spróbuj jeszcze raz.");
                password = null;
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(Title, L.T($"Nie udało się przywrócić ustawień:\n{ex.Message}"));
                return null;
            }
        }
        await Dialogs.MessageAsync(Title, L.T($"Ustawienia telefonu przywrócone (hasła: {secrets}). Zamknij program i uruchom go ponownie."));
        return L.T("Ustawienia przywrócone - uruchom program ponownie.");
    }
}
