using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Język interfejsu (⚙ → „Język / Language”, kreator): zapis w config.json, zmiana po ponownym uruchomieniu.</summary>
public partial class MainWindow
{
    /// <summary>Pozycje wyboru: ustawienie i etykieta (nazwy języków zawsze w ich własnym języku).</summary>
    public static (string Setting, string Label)[] LanguageChoices() => new[]
    {
        (L.SystemSetting, L.T("Jak w systemie") + " (" + (L.SystemLanguage() == L.Polish ? "Polski" : "English") + ")"),
        (L.Polish, "Polski"),
        (L.English, "English"),
    };

    MenuItem BuildLanguageMenuItem()
    {
        var root = new MenuItem { Header = "Język / Language" }; // i18n: bez tłumaczenia
        foreach (var (setting, label) in LanguageChoices())
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = Cfg.Language == setting };
            mi.Click += (_, _) => SetLanguage(setting, ask: true);
            root.Items.Add(mi);
        }
        return root;
    }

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
            var answer = MessageBox.Show(this,
                "Język zmieni się po ponownym uruchomieniu programu. Uruchomić ponownie teraz?\n\n" + // i18n: bez tłumaczenia
                "The language will change after the program restarts. Restart now?", // i18n: bez tłumaczenia
                "Explorer3000", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }
        RestartApplication();
    }

    /// <summary>Uruchamia program od nowa: nowy proces czeka na koniec tego (jedna instancja), ten zapisuje stan i kończy.</summary>
    void RestartApplication()
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath ?? "Explorer3000.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(App.RestartFlag);
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T($"Nie udało się uruchomić programu ponownie: {ex.Message}"), "Explorer3000",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ExitApplication();
    }
}
