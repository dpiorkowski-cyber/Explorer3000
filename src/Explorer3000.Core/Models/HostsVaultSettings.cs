namespace Explorer3000.Models;

/// <summary>
/// Ustawienia okna „Baza hostów”: automatyczna blokada i kopie zapasowe. Bez haseł - hasło kopii jest w magazynie
/// haseł (<c>Remote.Secrets</c>, cel <c>Explorer3000/hosts-backup</c>), przy haśle głównym w zaszyfrowanej bazie.
/// </summary>
public sealed class HostsVaultSettings
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    /// <summary>Blokada zaszyfrowanej bazy po tylu minutach bez używania programu; 0 = wyłączona.</summary>
    public int AutoLockMinutes { get; set; } = 15;

    /// <summary>Okresowe kopie zaszyfrowane (.e3kbak) z hostami, hasłami i kluczami.</summary>
    public bool BackupEnabled { get; set; }

    public string? BackupFolder { get; set; }

    /// <summary>Kopia przy starcie programu (przy haśle głównym: po pierwszym odblokowaniu).</summary>
    public bool BackupAtStartup { get; set; } = true;

    /// <summary>Kopia, gdy od ostatniej minęła doba.</summary>
    public bool BackupDaily { get; set; } = true;

    /// <summary>Ile najnowszych kopii zostawić w folderze.</summary>
    public int BackupKeep { get; set; } = 10;

    /// <summary>Do kopii dołączać wszystkie klucze z ~/.ssh, nie tylko te używane przez hosty.</summary>
    public bool BackupAllKeys { get; set; }

    public DateTime? LastBackupUtc { get; set; }

    public void Normalize()
    {
        AutoLockMinutes = Math.Clamp(AutoLockMinutes, 0, 24 * 60);
        BackupKeep = Math.Clamp(BackupKeep, 1, 1000);
        if (string.IsNullOrWhiteSpace(BackupFolder)) BackupFolder = null;
    }
}
