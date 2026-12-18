using Avalonia.Controls;
using Explorer3000.Android.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Import serwerów z kopii desktopowego Explorer3000 (.e3kbak - zaszyfrowana hasłem eksportu albo kopii zapasowych):
/// hosty, zapamiętane hasła i klucze SSH. Na liście telefonu pojawiają się sposoby plikowe (SFTP / FTPS / FTP) i udziały SMB;
/// ustawienia programu z pełnej kopii są pomijane (dotyczą komputera). Plik otwiera się dotknięciem w panelu.
/// </summary>
public static class HostImport
{
    public static bool IsBackup(string path) => path.EndsWith(".e3kbak", StringComparison.OrdinalIgnoreCase);

    /// <summary>True, gdy coś zaimportowano.</summary>
    /// <param name="intro">Pytanie zamiast domyślnego (kopia z komputera), np. przy przywracaniu kopii telefonu.</param>
    public static async Task<bool> ImportAsync(string path, string? intro = null)
    {
        if (App.Hosts.IsLocked)
        {
            await Dialogs.MessageAsync(L.T("Import serwerów"), L.T("Baza serwerów jest zablokowana hasłem głównym - na telefonie nie da się jej jeszcze odblokować."));
            return false;
        }
        if (!await Dialogs.ConfirmAsync(L.T("Import serwerów"),
                intro ?? L.T($"{Path.GetFileName(path)} to kopia serwerów z Explorer3000 na komputerze. Zaimportować serwery, zapamiętane hasła i klucze SSH?"),
                L.T("Dalej")))
            return false;

        HostsImport? import = null;
        try
        {
            if (HostsImport.NeedsPassword(path))
            {
                string? error = null;
                while (import == null)
                {
                    var box = new TextBox { PasswordChar = '•' };
                    Dialogs.FocusOnShow(box, 0);
                    var body = new StackPanel { Spacing = 8 };
                    body.Children.Add(Dialogs.Text(L.T("Plik jest zaszyfrowany. Podaj hasło, którym go zapisano (hasło eksportu albo hasło kopii zapasowych).")));
                    if (error != null) body.Children.Add(new TextBlock { Text = error, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
                    body.Children.Add(box);
                    int r = await Dialogs.ShowAsync(L.T("Zaszyfrowany plik"), body,
                        new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Otwórz"), true) });
                    if (r != 1) return false;
                    var pw = box.Text ?? "";
                    try
                    {
                        // Argon2 - poza wątkiem UI.
                        import = await Busy(L.T("Odszyfrowywanie…"), () => HostsImport.Read(path, pw));
                    }
                    catch (WrongPasswordException)
                    {
                        error = L.T("Złe hasło albo plik jest uszkodzony. Spróbuj jeszcze raz.");
                    }
                }
            }
            else
            {
                import = await Busy(L.T("Odczyt…"), () => HostsImport.Read(path, null));
            }
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(L.T("Import serwerów"), L.T($"Nie udało się odczytać pliku:\n{ex.Message}"));
            return false;
        }

        var policy = DuplicatePolicy.Skip;
        var duplicates = import.Duplicates(App.Hosts.Database);
        if (duplicates.Count > 0)
        {
            int c = await Dialogs.ChooseAsync(L.T($"Serwery, które już są na liście: {duplicates.Count}"),
                new[] { L.T("Pomiń (zostaw obecne)"), L.T("Zastąp z kopii"), L.T("Zachowaj oba") });
            if (c < 0) return false;
            policy = c switch { 1 => DuplicatePolicy.Replace, 2 => DuplicatePolicy.KeepBoth, _ => DuplicatePolicy.Skip };
        }

        var imp = import;
        // Klucze o tej samej nazwie, ale innej treści, trafiają pod nową nazwą (nic nie jest nadpisywane).
        HostsImportSummary summary;
        try
        {
            summary = await Busy(L.T("Import…"), () => HostsVault.Apply(App.Hosts, Remote.Secrets, imp, policy, SshKeys.Folder, Array.Empty<string>()));
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(L.T("Import serwerów"), L.T($"Import się nie udał:\n{ex.Message}"));
            return false;
        }

        int fileHosts = imp.Incoming.Hosts.Count(h => PhoneServers.Of(h).Any());
        var note = fileHosts < imp.HostCount
            ? "\n\n" + L.T($"Na telefonie widać tylko serwery z dostępem do plików (SFTP, FTPS, FTP, WebDAV, SMB): {fileHosts} z {imp.HostCount}. Pozostałe (np. tylko pulpit zdalny) są w bazie, ale ukryte.")
            : "";
        await Dialogs.MessageAsync(L.T("Import zakończony"), summary.Describe() + note);
        return true;
    }

    static async Task<T> Busy<T>(string title, Func<T> work)
    {
        // Odszyfrowania nie da się przerwać - „Przerwij” tylko chowa okno (cts celowo bez Dispose).
        var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(title, cts);
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            progress.Close();
        }
    }
}
