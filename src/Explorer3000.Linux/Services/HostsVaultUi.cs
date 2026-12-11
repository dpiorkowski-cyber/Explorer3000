using Avalonia.Controls;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Hasło główne i okno „Baza hostów” (eksport, import, hasło główne, kopie zapasowe, blokada).
/// Punkt styku dla sekcji „Hosty”. Do zrobienia: agent „sejf”.
/// </summary>
public static class HostsVaultUi
{
    /// <summary>Przed użyciem sekcji: gdy baza jest zaszyfrowana i zablokowana, pyta o hasło główne. False = anulowano.</summary>
    public static Task<bool> EnsureUnlockedAsync(Window? owner) => Task.FromResult(!App.Hosts.IsLocked);

    /// <summary>Okno „Baza hostów”.</summary>
    public static Task ShowAsync(Window? owner) => Task.CompletedTask;
}
