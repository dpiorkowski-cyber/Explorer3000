namespace Explorer3000.Services;

/// <summary>Zmiany z drugiego komputera, które czekają we wspólnym pliku.</summary>
/// <param name="Revision">Po czym poznać tę samą wersję pliku.</param>
/// <param name="Computer">Kto je zapisał; null = nieznany, bo bez hasła pliku nie da się otworzyć.</param>
public sealed record SharedNews(string Revision, string? Computer)
{
    public string Title => string.IsNullOrEmpty(Computer)
        ? L.T("Wspólne ustawienia zmieniły się na drugim komputerze")
        : L.T($"Nowe wspólne ustawienia z komputera {Computer}");
}

/// <summary>
/// Pilnuje wspólnego pliku, gdy program działa: chmura przynosi go bez pytania, a synchronizacja rusza tylko przy starcie
/// albo na kliknięcie. O każdej wersji mówi raz, o zapisanej stąd wcale. Okno woła <see cref="Check"/> co <see cref="Next"/>.
/// </summary>
/// <remarks>Obserwowanie folderu przez system nie działa na udziałach sieciowych, a odczyt daty dwóch plików nic nie kosztuje.</remarks>
public sealed class SharedNewsWatch(string? stateDir = null)
{
    static readonly TimeSpan Calm = TimeSpan.FromSeconds(30), Arriving = TimeSpan.FromSeconds(3);
    string? _seen, _handled, _file;

    /// <summary>Co czeka na synchronizację; null = nic.</summary>
    public SharedNews? News { get; private set; }

    public TimeSpan Next => _seen == _handled ? Calm : Arriving;

    /// <summary>Jedno sprawdzenie, poza wątkiem okna.</summary>
    /// <param name="password">Hasło pliku; null = brak albo jest w zablokowanej bazie hostów.</param>
    /// <returns>Czy <see cref="News"/> się zmieniło: trzeba pokazać powiadomienie albo je schować.</returns>
    public bool Check(string? folder, Func<string?> password, bool locked = false)
    {
        var now = $"{locked} {SharedSettingsSync.Stamp(folder, stateDir)}";
        if (now != _seen)
        {
            _seen = now; // chmura może jeszcze pisać: plik ma być taki sam przy dwóch sprawdzeniach
            return false;
        }
        if (now == _handled) return false;
        _handled = now;
        var before = News;
        if (string.IsNullOrEmpty(folder)) News = null;
        else
        {
            var file = SharedSettingsSync.FileStamp(folder);
            if (file == null) return false; // folder odłączony albo plik w trakcie podmiany
            try { News = SharedSettingsSync.FindNews(folder, locked ? null : password(), stateDir); }
            catch (Exception ex) when (ex is SharedSettingsException or WrongPasswordException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return false; // powód pokazuje okno wspólnych ustawień
            }
            bool same = file == _file;
            _file = file;
            if (same && before != null && News != null) return false; // po odblokowaniu bazy znamy tylko nadawcę tej samej wersji
        }
        return News?.Revision != before?.Revision;
    }
}
