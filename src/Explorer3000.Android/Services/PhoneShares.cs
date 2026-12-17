using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Android.Services;

/// <summary>
/// Foldery udostępnione z telefonu: lista w config.json (<see cref="AppConfig.SharedFolders"/>, ten sam format co na
/// desktopie), serwery z Core (<see cref="ShareManager"/>, na Androidzie tylko FTPS - strona HTTPS wymaga Kestrela,
/// którego tu nie ma). Dopóki coś działa - usługa pierwszoplanowa z powiadomieniem (<see cref="ShareService"/>).
/// </summary>
public static class PhoneShares
{
    static AppConfig? _config;

    static AppConfig Config => _config ??= ConfigService.Load();

    /// <summary>Zmiana listy albo stanu udostępnienia (w wątku UI).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<SharedFolder> All => Config.SharedFolders;

    public static void Init()
    {
        ShareManager.Changed += _ =>
        {
            UpdateService();
            Dispatcher.UIThread.Post(() => Changed?.Invoke());
        };
        // Zgoda na powiadomienia przychodzi już po starcie usługi - powiadomienie trzeba wysłać jeszcze raz.
        App.Resumed += () =>
        {
            if (Config.SharedFolders.Any(s => ShareManager.IsRunning(s.Id))) UpdateService();
        };
    }

    public static SharedFolder? Find(string id) => Config.SharedFolders.FirstOrDefault(s => s.Id == id);

    /// <summary>Nowe albo zmienione udostępnienie (po zmianie działające startuje od nowa - robi to okno).</summary>
    public static void Save(SharedFolder share)
    {
        var list = Config.SharedFolders;
        int i = list.FindIndex(s => s.Id == share.Id);
        if (i >= 0) list[i] = share;
        else list.Add(share);
        ConfigService.Save(Config);
        Changed?.Invoke();
    }

    public static async Task RemoveAsync(SharedFolder share)
    {
        await ShareManager.ForgetAsync(share);
        Config.SharedFolders.RemoveAll(s => s.Id == share.Id);
        ConfigService.Save(Config);
        Changed?.Invoke();
    }

    /// <summary>Uruchomione udostępnienia - powiadomienie z adresami albo koniec usługi.</summary>
    static void UpdateService()
    {
        var running = Config.SharedFolders.Where(s => ShareManager.IsRunning(s.Id)).ToList();
        if (running.Count == 0)
        {
            ShareService.Hide();
            return;
        }
        var lan = LanAddresses.Get();
        var lines = running.Select(s => ShareManager.Addresses(s, lan).FirstOrDefault() is { } a ? $"{s.Name}: {a}" : s.Name);
        ShareService.Show(string.Join("\n", lines));
    }
}
