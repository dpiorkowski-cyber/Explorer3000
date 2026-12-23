using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Polecenia „przed” i „po” w jednym oknie przebiegu (oba systemy): „przed” raz, także po ponownej analizie, „po” raz.
/// Gdy „po” już poszło (kolejka wstrzymała przebieg i uruchomiła je w tle), a użytkownik potem i tak każe wykonać,
/// cykl zaczyna się od nowa - inaczej pliki szłyby przy działającej usłudze i bez „po”.
/// </summary>
public sealed class RunHooksState
{
    bool _before, _after;

    public bool NeedsBefore => !_before;

    public void BeforeDone() => _before = true;

    /// <summary>true = teraz trzeba uruchomić „po” (raz i tylko po udanym „przed”).</summary>
    public bool TakeAfter()
    {
        if (!_before || _after) return false;
        _after = true;
        return true;
    }

    /// <summary>Przed nowym wykonaniem: true = „po” już poszło, więc od nowa: „przed” i analiza.</summary>
    public bool RestartIfAfterRan()
    {
        if (!_after) return false;
        _before = _after = false;
        return true;
    }

    /// <summary>„Przed” się wykonało (np. zatrzymana usługa), a „po” jeszcze nie.</summary>
    public bool AfterPending(SyncJob job) => _before && !_after && job.After is { IsSet: true };
}
