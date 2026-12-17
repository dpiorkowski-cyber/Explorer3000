using Avalonia.Controls;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Język interfejsu (⚙ → „Język / Language”, kreator): zapis w config.json, zmiana po ponownym uruchomieniu.</summary>
public sealed partial class MainWindow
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
            var mi = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox, IsChecked = Cfg.Language == setting };
            mi.Click += (_, _) => _ = SetLanguageAsync(setting, ask: true);
            root.Items.Add(mi);
        }
        return root;
    }

    /// <summary>Zapisuje wybór; gdy zmienia język, proponuje (albo od razu robi) ponowne uruchomienie.</summary>
    async Task SetLanguageAsync(string setting, bool ask)
    {
        bool changes = L.Resolve(setting) != L.Language;
        Cfg.Language = setting;
        ConfigService.Save(Cfg);
        if (!changes) return;
        // W obu językach naraz: użytkownik właśnie zmienia język, więc nie wiadomo, który rozumie.
        if (ask && !await Dialogs.Confirm(this, "Explorer3000",
                "Język zmieni się po ponownym uruchomieniu programu. Uruchomić ponownie teraz?\n\n" + // i18n: bez tłumaczenia
                "The language will change after the program restarts. Restart now?", // i18n: bez tłumaczenia
                "Tak / Yes", "Nie / No")) // i18n: bez tłumaczenia
            return;
        RestartApplication();
    }

    /// <summary>Uruchamia program od nowa: nowy proces czeka na koniec tego (jedna instancja), ten zapisuje stan i kończy.</summary>
    internal void RestartApplication()
    {
        try { SingleInstance.StartReplacement(); }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się uruchomić programu ponownie: {ex.Message}"));
            return;
        }
        ExitApplication();
    }
}
