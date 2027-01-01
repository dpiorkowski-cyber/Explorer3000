using Explorer3000.Controls;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Język interfejsu (⚙ → Ustawienia programu → „Język / Language”, kreator): zapis w config.json, zmiana po ponownym uruchomieniu.</summary>
public partial class MainWindow
{
    /// <summary>Pozycje wyboru: ustawienie i etykieta (nazwy języków zawsze w ich własnym języku).</summary>
    public static (string Setting, string Label)[] LanguageChoices() => new[]
    {
        (L.SystemSetting, L.T("Jak w systemie") + " (" + (L.SystemLanguage() == L.Polish ? "Polski" : "English") + ")"),
        (L.Polish, "Polski"),
        (L.English, "English"),
    };

    /// <summary>Zapisuje wybór; gdy zmienia język, proponuje (albo od razu robi) ponowne uruchomienie.</summary>
    void SetLanguage(string setting, bool ask)
    {
        bool changes = L.Resolve(setting) != L.Language;
        Cfg.Language = setting;
        ConfigService.Save(Cfg);
        if (!changes) return;
        if (ask)
        {
            // W obu językach naraz: użytkownik właśnie zmienia język, więc nie wiadomo, który rozumie.
            if (!Pieces.Confirm(this, "Explorer3000",
                    "Język zmieni się po ponownym uruchomieniu programu. Uruchomić ponownie teraz?\n\n" + // i18n: bez tłumaczenia
                    "The language will change after the program restarts. Restart now?", // i18n: bez tłumaczenia
                    "Tak / Yes", "Nie / No")) // i18n: bez tłumaczenia
                return;
        }
        RestartApplication();
    }

    bool _restartPending;

    /// <summary>
    /// Uruchamia program od nowa. Nowy proces startuje dopiero, gdy ten naprawdę się zamyka: przy trwającej operacji na
    /// plikach najpierw pada pytanie, a nowy proces czekałby na koniec starego tylko 20 s.
    /// </summary>
    internal void RestartApplication()
    {
        _restartPending = true;
        ExitApplication();
    }

    void StartPendingRestart()
    {
        if (!_restartPending || App.SessionEnded) return;
        try { SingleInstance.StartReplacement(); }
        catch (Exception ex)
        {
            MessageBox.Show(L.T($"Nie udało się uruchomić programu ponownie: {ex.Message}"), "Explorer3000",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Użytkownik został w programie: po przywróceniu kopii zmiany ustawień nie będą już zapisywane.</summary>
    void CancelPendingRestart()
    {
        _restartPending = false;
        if (ConfigService.Frozen)
            App.Ops.Warn(L.T("Przywrócone ustawienia zaczną działać po ponownym uruchomieniu programu. Do tego czasu zmiany ustawień nie są zapisywane."));
    }
}
