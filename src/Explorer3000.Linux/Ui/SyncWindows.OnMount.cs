using Avalonia.Controls;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>„Uruchom, gdy podłączę dysk celu” (4.9) w oknie zadania - tylko gdy cel ma zapamiętany dysk (UUID).</summary>
public sealed partial class SyncJobWindow
{
    readonly CheckBox _onMount = new();

    void AddMountOption(SyncJob src)
    {
        _onMount.IsChecked = src.RunOnTargetMount;
        if (!SyncOnMount.CanOffer(src)) return; // bez dysku celu opcja zostaje, jak była (niewidoczna)
        _onMount.Content = L.T("Uruchom, gdy podłączę dysk celu"); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_onMount, L.T("Zamontowanie dysku, na którym leży folder docelowy, uruchamia zadanie (raz na podłączenie), z tymi samymi zabezpieczeniami co harmonogram."));
        _onMount.Margin = new Avalonia.Thickness(0, 6, 0, 0); // układ: raz, przy budowaniu okna
        Body.Children.Add(_onMount);
        var help = Look.Text(L.T("Działa, gdy Explorer3000 jest uruchomiony - także w tle, z ikoną w zasobniku (opcja „Działaj w tle” w ustawieniach programu). Dysk podłączony już przy starcie programu nie uruchamia zadania. Powiadomienie pokaże start i koniec."), 12, muted: true);
        help.TextWrapping = TextWrapping.Wrap;
        help.Margin = new Avalonia.Thickness(28, 0, 0, 0);
        Body.Children.Add(help);
    }
}
