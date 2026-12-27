using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Magazyn haseł aplikacji (<see cref="Remote.Secrets"/>): przy haśle głównym hasła serwerów i kluczy są w zaszyfrowanej
/// bazie hostów, bez hasła głównego - w magazynie systemu (Menedżer poświadczeń Windows / Secret Service).
/// Dzięki temu inny program użytkownika nie wyciągnie ich z magazynu systemu (tam ich wtedy nie ma).
///
/// Zablokowana baza: <see cref="UnlockHook"/> (z wątku w tle) pyta o hasło główne; z wątku UI nie pytamy (nie da się
/// czekać), wtedy Get zwraca null i połączenie zapyta o hasło serwera zwyczajnie.
///
/// Pamięć: klucz z hasła głównego jest tylko w <see cref="SecureBox.Key"/> i jest zerowany przy blokadzie; hasła w bazie
/// są w pamięci tylko jako szyfrogramy, a jawne powstaje na czas jednego <see cref="Get"/>. Ograniczenie .NET: zwrócony
/// napis (string) jest niezmienny i nie da się go pewnie wyzerować - zostaje w pamięci, aż odśmieca go GC (biblioteki
/// SSH.NET i FluentFTP i tak przyjmują hasło jako string). Bufory bajtów po drodze są zerowane.
/// </summary>
public sealed class VaultSecretStore : ISecretStore
{
    readonly HostsStore _hosts;
    readonly object _unlockGate = new();
    readonly HashSet<string> _served = new(StringComparer.OrdinalIgnoreCase);
    long _lastCancelTicks;

    public VaultSecretStore(HostsStore hosts, ISecretStore? system)
    {
        _hosts = hosts;
        System = system;
        hosts.Locking += OnLocking;
    }

    /// <summary>Magazyn systemu (używany, gdy baza nie ma hasła głównego).</summary>
    public ISecretStore? System { get; }

    /// <summary>Pytanie o hasło główne z wątku w tle; czeka na odpowiedź. True = baza odblokowana.</summary>
    public Func<bool>? UnlockHook { get; set; }

    /// <summary>Czy wołający jest wątkiem UI (tam nie wolno czekać na okno hasła).</summary>
    public Func<bool>? IsUiThread { get; set; }

    /// <summary>Hasło wzięte z bazy (aktywność dla automatycznej blokady).</summary>
    public event Action? Used;

    /// <summary>
    /// Baza za chwilę się zablokuje: cele haseł, które w tej sesji odblokowania wyszły z bazy do połączeń.
    /// Aplikacja rozłącza te połączenia (biblioteki trzymają hasło w pamięci, dopóki sesja żyje).
    /// </summary>
    public event Action<IReadOnlyCollection<string>>? Locked;

    void OnLocking()
    {
        List<string> served;
        lock (_served)
        {
            served = _served.ToList();
            _served.Clear();
        }
        SecretMask.Forget();
        try { Locked?.Invoke(served); } catch { }
    }

    /// <summary>Widok bez śledzenia „wydanych” haseł - do eksportu i kopii (to nie są połączenia).</summary>
    public ISecretStore Quiet => new QuietView(this);

    public string? Get(string target) => Get(target, track: true);

    string? Get(string target, bool track)
    {
        if (!_hosts.IsEncrypted) return System?.Get(target);
        if (_hosts.IsLocked && !TryUnlock()) return null;
        var s = _hosts.GetSecret(target);
        if (s != null && track)
        {
            SecretMask.Remember(s);
            lock (_served) _served.Add(target);
            try { Used?.Invoke(); } catch { }
        }
        return s;
    }

    public void Set(string target, string user, string secret)
    {
        SecretMask.Remember(secret);
        if (!_hosts.IsEncrypted)
        {
            if (System == null) throw new InvalidOperationException(L.T("Brak magazynu haseł - hasło nie zostało zapamiętane."));
            System.Set(target, user, secret);
            return;
        }
        if (_hosts.IsLocked && !TryUnlock())
            throw new InvalidOperationException(L.T("Baza hostów jest zablokowana - hasło nie zostało zapamiętane."));
        _hosts.SetSecret(target, user, secret);
    }

    /// <summary>„Zapomnij hasło”: z bazy i (dla porządku, np. resztki sprzed hasła głównego) z magazynu systemu.</summary>
    public void Delete(string target)
    {
        try { System?.Delete(target); } catch { }
        if (!_hosts.IsEncrypted) return;
        if (_hosts.IsLocked && !TryUnlock()) return;
        _hosts.DeleteSecret(target);
    }

    /// <summary>Hasło główne włączone (hasła w zaszyfrowanej bazie, nie w magazynie systemu).</summary>
    public bool IsEncrypted => _hosts.IsEncrypted;

    /// <summary>Hasło główne włączone, a baza zablokowana (hasła niedostępne bez odblokowania).</summary>
    public bool IsLocked => _hosts.IsEncrypted && _hosts.IsLocked;

    /// <summary>
    /// Odblokowanie na żądanie (okno hasła głównego przez <see cref="UnlockHook"/>), nie w wątku UI.
    /// True = baza bez hasła głównego albo odblokowana. To zawsze skutek kliknięcia użytkownika, więc pyta także tuż po
    /// anulowaniu: „Zapisz” w oknie udostępnienia bez pytania zatrzymywałby działające udostępnienie.
    /// </summary>
    public bool EnsureUnlocked() => !IsLocked || TryUnlock(asked: true);

    /// <summary>Czy hasło jest zapamiętane (bez odszyfrowania i bez liczenia jako użycie). Zablokowana baza: false.</summary>
    public bool Exists(string target) => _hosts.IsEncrypted ? _hosts.HasSecret(target) : System?.Exists(target) == true;

    /// <summary>Cele w bazie (przy haśle głównym) albo lista magazynu systemu.</summary>
    public IReadOnlyList<SecretEntry>? List() => _hosts.IsEncrypted
        ? _hosts.SecretTargets.Select(t => new SecretEntry(t, _hosts.SecretUser(t) ?? "")).ToList()
        : System?.List();

    bool TryUnlock(bool asked = false)
    {
        if (UnlockHook == null || IsUiThread?.Invoke() == true) return false;
        lock (_unlockGate)
        {
            if (!_hosts.IsLocked) return true;
            // Anulowane przed chwilą: kolejne wątki (np. druga sesja FTP) nie pokazują okna od nowa.
            if (!asked && Environment.TickCount64 - Interlocked.Read(ref _lastCancelTicks) < 3000) return false;
            bool ok;
            try { ok = UnlockHook() && !_hosts.IsLocked; }
            catch { ok = false; }
            if (!ok) Interlocked.Exchange(ref _lastCancelTicks, Environment.TickCount64);
            return ok;
        }
    }

    // ---------------------------------------------------------- przenoszenie haseł przy włączaniu / wyłączaniu hasła głównego

    /// <summary>
    /// Włącza hasło główne (albo zmienia, gdy już jest). Przy włączaniu przenosi hasła podanych celów z magazynu systemu
    /// do zaszyfrowanej bazy i dopiero po udanym zapisie usuwa je z magazynu systemu. Zwraca liczbę przeniesionych.
    /// Argon2: nie w wątku UI.
    /// </summary>
    public int EnablePassword(string password, IEnumerable<(string Target, string User)> targets)
    {
        if (_hosts.IsEncrypted)
        {
            _hosts.SetPassword(password);
            return 0;
        }
        var items = new List<(string Target, string User, string Secret)>();
        foreach (var (target, user) in targets.DistinctBy(t => t.Target, StringComparer.OrdinalIgnoreCase))
        {
            string? s = null;
            bool exists = false;
            try { s = System?.Get(target); } catch { }
            if (s == null)
            {
                try { exists = System?.Exists(target) == true; } catch { }
            }
            // Wpis jest, a hasła nie da się odczytać (zablokowany pęk kluczy): po włączeniu hasła głównego program
            // czytałby tylko bazę, więc takie hasło by dla niego zniknęło. Nic nie zmieniamy.
            if (exists) throw new InvalidOperationException(L.T($"Nie udało się odczytać hasła „{target}” z magazynu systemu (zablokowany pęk kluczy?). Hasło główne nie zostało włączone."));
            if (s != null) items.Add((target, user, s));
        }
        _hosts.SetPassword(password, items);
        foreach (var (target, _, _) in items)
        {
            try { System?.Delete(target); } catch { }
        }
        return items.Count;
    }

    public sealed record DisableResult(bool Removed, int Moved, IReadOnlyList<string> Failed);

    /// <summary>
    /// Wyłącza hasło główne: hasła z bazy wracają do magazynu systemu. Gdy któregoś nie da się zapisać (np. brak
    /// secret-tool) i <paramref name="dropUnmovable"/> = false, nic się nie zmienia (przeniesione są cofane) -
    /// aplikacja pyta użytkownika i woła ponownie z true (te hasła przepadną).
    /// </summary>
    public DisableResult DisablePassword(bool dropUnmovable)
    {
        if (!_hosts.IsEncrypted) return new DisableResult(true, 0, Array.Empty<string>());
        if (_hosts.IsLocked) throw new InvalidOperationException(L.T("Najpierw odblokuj bazę hostów."));
        var moved = new List<string>();
        var failed = new List<string>();
        foreach (var target in _hosts.SecretTargets)
        {
            var secret = _hosts.GetSecret(target);
            if (secret == null) continue;
            try
            {
                if (System == null) throw new InvalidOperationException();
                System.Set(target, _hosts.SecretUser(target) ?? "", secret);
                moved.Add(target);
            }
            catch
            {
                failed.Add(target);
            }
        }
        if (failed.Count > 0 && !dropUnmovable)
        {
            foreach (var t in moved)
            {
                try { System?.Delete(t); } catch { }
            }
            return new DisableResult(false, 0, failed);
        }
        _hosts.RemovePassword();
        return new DisableResult(true, moved.Count, failed);
    }

    sealed class QuietView(VaultSecretStore owner) : ISecretStore
    {
        public string? Get(string target) => owner.Get(target, track: false);
        public void Set(string target, string user, string secret) => owner.Set(target, user, secret);
        public void Delete(string target) => owner.Delete(target);
        public bool Exists(string target) => owner.Exists(target);
        public IReadOnlyList<SecretEntry>? List() => owner.List();
    }
}

/// <summary>Podgląd pliku do importu (.json albo .e3kbak) przed scaleniem z bazą.</summary>
public sealed class HostsImport
{
    public required string SourcePath { get; init; }
    public required bool Encrypted { get; init; }
    public required HostsBundleContent Content { get; init; }

    public HostsDatabase Incoming => Content.Hosts ?? new HostsDatabase();
    public int HostCount => Incoming.Hosts.Count;
    public int SecretCount => Content.Secrets.Count;
    public int KeyCount => Content.Keys.Count;

    /// <summary>Czy plik jest zaszyfrowany (trzeba zapytać o hasło eksportu).</summary>
    public static bool NeedsPassword(string path) => SecureBox.IsSecureBoxFile(path);

    /// <summary>Czyta plik. Zaszyfrowany: <see cref="WrongPasswordException"/> przy złym haśle (Argon2: nie w wątku UI).</summary>
    public static HostsImport Read(string path, string? password)
    {
        var data = File.ReadAllBytes(path);
        try
        {
            if (SecureBox.IsSecureBox(data))
            {
                if (password == null) throw new WrongPasswordException();
                return new HostsImport { SourcePath = path, Encrypted = true, Content = HostsBundle.Decrypt(data, password) };
            }
            return new HostsImport { SourcePath = path, Encrypted = false, Content = new HostsBundleContent { Hosts = HostsBundle.ImportHostsJson(data) } };
        }
        finally
        {
            Array.Clear(data);
        }
    }

    public List<HostEntry> Duplicates(HostsDatabase current) => HostsBundle.Duplicates(current, Incoming);
}

public sealed record HostsImportSummary(MergeResult Merge, int Secrets, int KeysWritten, IReadOnlyList<string> KeysRenamed)
{
    /// <summary>Kopia pliku bazy sprzed importu (przywrócenie: zamiana pliku przy zamkniętym programie).</summary>
    public string? PreviousCopy { get; init; }

    /// <summary>Kopie kluczy zastąpionych przez import.</summary>
    public IReadOnlyList<string> KeysKept { get; init; } = Array.Empty<string>();

    /// <summary>Pliki z paczki, których nie zapisano (to nie klucze albo błąd zapisu).</summary>
    public IReadOnlyList<string> KeysFailed { get; init; } = Array.Empty<string>();

    public string Describe()
    {
        var lines = new List<string>
        {
            L.T($"Dodane hosty: {Merge.Added}"),
            L.T($"Zastąpione: {Merge.Replaced}"),
            L.T($"Pominięte (już były): {Merge.Skipped}"),
            L.T($"Hasła zapisane: {Secrets}"),
            L.T($"Klucze SSH zapisane: {KeysWritten}"),
        };
        if (KeysRenamed.Count > 0) lines.Add(L.T($"Klucze zapisane pod nową nazwą (stary plik został): {string.Join(", ", KeysRenamed.Select(Path.GetFileName))}"));
        if (KeysKept.Count > 0) lines.Add(L.T($"Poprzednie klucze zostały jako: {string.Join(", ", KeysKept.Select(Path.GetFileName))}"));
        if (KeysFailed.Count > 0) lines.Add(L.T($"Pliki z paczki, których nie zapisano: {string.Join(", ", KeysFailed)}"));
        if (PreviousCopy != null) lines.Add(L.T($"Baza sprzed importu: {PreviousCopy}"));
        return string.Join("\n", lines);
    }
}

/// <summary>
/// Logika okna „Baza hostów” wspólna dla Windows i Linuksa: cele haseł do przeniesienia, siła hasła,
/// eksport, import (klucze → ścieżki → scalenie → hasła) i kopie zapasowe.
/// </summary>
public static class HostsVault
{
    /// <summary>Hasło do kopii zapasowych w magazynie haseł (przy haśle głównym: w zaszyfrowanej bazie).</summary>
    public const string BackupSecretTarget = "Explorer3000/hosts-backup";

    /// <summary>Wszystkie cele haseł, które mogą należeć do hostów i połączeń (z użytkownikiem do zapisu w magazynie).</summary>
    public static List<(string Target, string User)> KnownTargets(HostsDatabase db, IEnumerable<RemoteConnection>? extra = null)
    {
        var list = new List<(string, string)>();
        foreach (var h in db.Hosts)
        {
            foreach (var m in h.Methods) list.Add((h.SecretTarget(m), h.UserFor(m)));
            if (h.KeySecretTarget is { } kt) list.Add((kt, h.User));
        }
        foreach (var c in extra ?? Array.Empty<RemoteConnection>()) list.Add((c.CredentialTarget, c.User));
        list.Add((BackupSecretTarget, ""));
        list.Add((SharedSettingsSync.SecretTarget, ""));
        return list;
    }

    /// <summary>
    /// Jak <see cref="KnownTargets(HostsDatabase, IEnumerable{RemoteConnection}?)"/> plus hasła udostępnionych folderów,
    /// hasło certyfikatu udostępniania i sekrety jednorazowych linków - przy włączaniu hasła głównego też trafiają do bazy.
    /// </summary>
    public static List<(string Target, string User)> KnownTargets(HostsDatabase db, IEnumerable<RemoteConnection>? extra, IEnumerable<SharedFolder>? shares)
    {
        var list = KnownTargets(db, extra);
        foreach (var s in shares ?? Array.Empty<SharedFolder>()) list.Add((s.SecretTarget, s.User));
        list.Add((Sharing.ShareCertificate.SecretTarget, ""));
        list.Add((Sharing.SmbNames.CurrentSambaPasswordTarget, Environment.UserName));
        foreach (var l in Sharing.ShareLinks.Active) list.Add((l.SecretTarget, LinkUser(l)));
        return list;
    }

    /// <summary>Ostrzeżenie o słabym haśle (nie blokuje) albo null.</summary>
    public static string? PasswordWarning(string password)
    {
        if (password.Length == 0) return null;
        if (password.Length < 8) return L.T($"Bardzo krótkie hasło ({password.Length} {L.Pl(password.Length, "znak", "znaki", "znaków")}). Ktoś z kopią pliku może je zgadnąć - lepiej co najmniej 12 znaków albo kilka słów.");
        if (password.Length < 12) return L.T($"Krótkie hasło ({password.Length} znaków). Zalecane co najmniej 12 znaków albo kilka przypadkowych słów.");
        if (password.Distinct().Count() < 5) return L.T("Mało różnych znaków - takie hasło łatwiej zgadnąć.");
        return null;
    }

    /// <summary>Pełna paczka (hosty, hasła, klucze używane przez hosty, opcjonalnie wszystkie klucze z ~/.ssh).</summary>
    public static HostsBundleContent CollectFull(HostsStore store, ISecretStore? secrets, bool allKeys)
    {
        var extra = allKeys ? SshKeys.List().Select(k => k.Path) : null;
        var quiet = secrets is VaultSecretStore v ? v.Quiet : secrets;
        int locks = store.LockCount;
        var content = HostsBundle.Collect(store.Snapshot(), quiet, includeSecrets: true, extra);
        if (ProgramConfig?.Invoke() is { } cfg) AddProgram(content, cfg, quiet);
        // Blokada w trakcie zbierania = części haseł brakuje: taka kopia nie może trafić do pliku.
        if (store.LockCount != locks) throw new InvalidOperationException(L.T("Baza hostów zablokowała się w trakcie - kopia nie została zapisana."));
        return content;
    }

    /// <summary>
    /// Bieżąca konfiguracja programu do pełnej kopii (ustawia aplikacja przy starcie). Null = kopia tylko hostów
    /// (np. tryb bez okna). Decyzja właściciela 2026-12-17: pełny eksport i kopie zapasowe = kopia całego programu.
    /// </summary>
    public static Func<AppConfig?>? ProgramConfig { get; set; }

    /// <summary>„Użytkownik” wpisu sekretu linku w magazynie: termin ważności (sprzątanie wygasłych).</summary>
    internal static string LinkUser(ShareLink l) => l.Expires.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Dokłada do paczki config.json, style.css, motywy, hasła udostępnionych folderów i sekrety jednorazowych linków.</summary>
    public static void AddProgram(HostsBundleContent content, AppConfig cfg, ISecretStore? secrets)
    {
        content.Config = System.Text.Json.Nodes.JsonNode.Parse(ConfigService.Serialize(cfg));
        try { content.Style = UserStyleFile.ReadText(StylePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { content.Unreadable.Add(UserStyle.FileName); }
        content.Themes = ThemeStore.ForBackup(content.Unreadable);
        if (secrets == null) return;
        var targets = cfg.SharedFolders.Select(s => (s.SecretTarget, s.User))
            .Append((Sharing.SmbNames.CurrentSambaPasswordTarget, Environment.UserName))
            .Concat(cfg.ShareLinks.Select(l => (l.SecretTarget, LinkUser(l))));
        foreach (var (target, user) in targets) HostsBundle.AddSecret(content, secrets, target, user);
    }

    /// <summary>Ustawienia programu z kopii (do podglądu przed przywróceniem) albo null, gdy kopia ich nie ma.</summary>
    public static AppConfig? ProgramIn(HostsBundleContent content) =>
        content.Config == null ? null : ConfigService.Parse(content.Config.ToJsonString());

    /// <summary>
    /// Programy, które wnoszą ustawienia z kopii - do pokazania przed przywróceniem, bez skracania: własne akcje menu
    /// (jak przy imporcie menu), polecenia „przed / po” zadań i program VNC z dawnych ustawień (dostaje zgodę bez
    /// pytania, <see cref="HostLaunchers.MigrateLegacyVnc"/>). Pusty tekst, gdy kopia niczego takiego nie ma.
    /// </summary>
    public static string CommandPreview(AppConfig cfg)
    {
        static string Command(string program, string arguments) => $"    {PathUtil.Printable(program)} {PathUtil.Printable(arguments)}";
        var parts = new List<string>();
        if (cfg.Menu.CustomActions.Count > 0)
            parts.Add(L.T("Własne akcje menu:") + "\n\n" + MenuConfig.ImportPreview(cfg.Menu.CustomActions));
        var hooks = cfg.SyncJobs
            .SelectMany(j => new[] { (Job: j.Name, When: L.T("przed"), Hook: j.Before), (Job: j.Name, When: L.T("po"), Hook: j.After) })
            .Where(h => h.Hook?.IsSet == true)
            .Select(h => $"• {PathUtil.Printable(h.Job)} ({h.When})\n{Command(h.Hook!.Program, h.Hook.Arguments)}").ToList();
        if (hooks.Count > 0) parts.Add(L.T("Polecenia zadań synchronizacji:") + "\n\n" + string.Join("\n\n", hooks));
        var viewers = cfg.HostViewers;
        var vnc = new List<string>();
        if (viewers.VncMode == HostViewerSettings.Custom && !string.IsNullOrWhiteSpace(viewers.VncProgram))
            vnc.Add(Command(viewers.VncProgram, viewers.VncArguments));
        if (!string.IsNullOrWhiteSpace(viewers.TightVncPath)) vnc.Add(Command(viewers.TightVncPath, ""));
        if (vnc.Count > 0) parts.Add(L.T("Program VNC (uruchamiany przy łączeniu z hostem):") + "\n\n" + string.Join("\n", vnc));
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Przywraca ustawienia programu z kopii: config.json (obecny zostaje jako kopia obok), hasła udostępnionych folderów
    /// i sekrety jednorazowych linków.
    /// Potem program musi się uruchomić ponownie (zapis konfiguracji jest wstrzymany). Nie w wątku UI. Zwraca liczbę haseł.
    /// </summary>
    public static int RestoreProgram(HostsBundleContent content, ISecretStore? secrets)
    {
        var cfg = ProgramIn(content) ?? throw new InvalidDataException(L.T("Ta kopia nie zawiera ustawień programu."));
        // Najpierw config.json: gdy się nie da (brak miejsca, plik tylko do odczytu), hasła zostają nietknięte.
        ConfigService.ReplaceFile(content.Config!.ToJsonString());
        RestoreStyle(content.Style);
        ThemeStore.Restore(content.Themes);
        int restored = 0;
        if (secrets != null)
        {
            var target = secrets is VaultSecretStore v ? v.Quiet : secrets;
            var allowed = cfg.SharedFolders.Select(s => s.SecretTarget).Append(Sharing.SmbNames.CurrentSambaPasswordTarget)
                .Concat(cfg.ShareLinks.Select(l => l.SecretTarget)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            restored = HostsBundle.RestoreSecrets(content, target, overwrite: true, allowed);
        }
        return restored;
    }

    static string StylePath => Path.Combine(ConfigService.Dir, UserStyle.FileName);

    /// <summary>style.css z kopii; obecny z inną treścią zostaje obok, jak config.json. Kopia bez niego nic nie zmienia.</summary>
    static void RestoreStyle(string? style)
    {
        if (string.IsNullOrEmpty(style)) return;
        try
        {
            if (UserStyleFile.ReadText(StylePath) is { } now)
            {
                if (now == style) return;
                SafeFile.CopyAside(StylePath, "przed-przywroceniem");
            }
            SafeFile.Write(StylePath, System.Text.Encoding.UTF8.GetBytes(style));
        }
        // Same kolory: nie warto przez nie przerywać przywracania, w którym config.json jest już podmieniony.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex, UserStyle.FileName); }
    }

    /// <summary>
    /// Import: klucze do <paramref name="keyFolder"/> (te z <paramref name="overwriteKeys"/> nadpisane, inne kolizje pod
    /// nową nazwą), ścieżki kluczy w hostach i celach haseł, scalenie z bazą i hasła do magazynu.
    /// Przy „pomiń” i „zachowaj oba” istniejące hasła zostają; przy „zastąp” są nadpisywane.
    /// </summary>
    public static HostsImportSummary Apply(HostsStore store, ISecretStore? secrets, HostsImport import, DuplicatePolicy policy,
        string keyFolder, IReadOnlyCollection<string> overwriteKeys)
    {
        var content = import.Content;
        if (store.IsLocked) throw new InvalidOperationException(L.T("Baza hostów jest zablokowana."));
        var previous = store.KeepCopy("przed-importem"); // stan do przywrócenia, gdy import okaże się pomyłką
        var failed = new List<string>();
        var kept = new List<string>();
        var written = content.Keys.Count > 0
            ? HostsBundle.RestoreKeys(content, keyFolder, p => overwriteKeys.Contains(p, StringComparer.OrdinalIgnoreCase), failed, kept)
            : new Dictionary<string, string>();
        // Nazwa z paczki (klucze słownika bez folderu) inna niż zapisana = zapisany pod nową nazwą.
        var renamed = written.Where(kv => content.Keys.Any(k => k.FileName == kv.Key)
                && !string.Equals(Path.GetFileName(kv.Key), Path.GetFileName(kv.Value), StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value).Distinct().ToList();

        var incoming = HostsBundle.ImportHostsJson(HostsBundle.ExportHostsJson(import.Incoming)); // kopia
        HostsBundle.RemapKeyPaths(incoming, written);
        MergeResult merge = new(0, 0, 0);
        store.Update(db => merge = HostsBundle.Merge(db, incoming, policy));

        int restored = 0;
        if (secrets != null && content.Secrets.Count > 0)
        {
            HostsBundle.RemapSecretTargets(content, written);
            var target = secrets is VaultSecretStore v ? v.Quiet : secrets;
            // Tylko hasła hostów z tej paczki (po zmianie ścieżek kluczy) - obca paczka nie nadpisze innych wpisów.
            var allowed = HostsBundle.TargetsOf(incoming);
            allowed.Remove(HostsVault.BackupSecretTarget);
            allowed.Remove(SharedSettingsSync.SecretTarget);
            restored = HostsBundle.RestoreSecrets(content, target, overwrite: policy == DuplicatePolicy.Replace, allowed);
        }
        return new HostsImportSummary(merge, restored, written.Values.Distinct().Count(), renamed) { PreviousCopy = previous, KeysFailed = failed, KeysKept = kept };
    }
}

/// <summary>
/// Okresowe kopie zaszyfrowane: przy starcie (przy haśle głównym - po pierwszym odblokowaniu) i/lub raz na dobę.
/// Zablokowana albo pusta baza: kopii nie ma (pusta nie wypycha dobrych starszych kopii z folderu).
/// </summary>
public sealed class HostsBackupScheduler
{
    readonly HostsStore _store;
    readonly Func<ISecretStore?> _secrets;
    readonly Func<HostsVaultSettings> _settings;
    readonly Action _saveSettings;
    readonly Func<DateTime> _clock;
    bool _startupPending = true;
    bool _warnedNoPassword;
    int _running;

    public HostsBackupScheduler(HostsStore store, Func<ISecretStore?> secrets, Func<HostsVaultSettings> settings, Action saveSettings, Func<DateTime>? clock = null)
    {
        _store = store;
        _secrets = secrets;
        _settings = settings;
        _saveSettings = saveSettings;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>Kopia zapisana (ścieżka). Z wątku w tle.</summary>
    public event Action<string>? Done;

    /// <summary>Kopia się nie udała (komunikat). Z wątku w tle; brak hasła kopii zgłaszany raz na uruchomienie.</summary>
    public event Action<string>? Failed;

    public bool IsDue()
    {
        var s = _settings();
        if (!s.BackupEnabled || string.IsNullOrWhiteSpace(s.BackupFolder)) return false;
        if (_startupPending && s.BackupAtStartup) return true;
        return s.BackupDaily && (s.LastBackupUtc is not { } last || _clock() - last >= TimeSpan.FromHours(24));
    }

    /// <summary>Sprawdza i (w tle) robi kopię, jeśli trzeba. Zwraca zadanie albo null, gdy nic do zrobienia.</summary>
    public Task? Check()
    {
        if (_store.IsLocked || !IsDue()) return null;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return null;
        return Task.Run(() =>
        {
            try
            {
                var path = RunCore();
                if (path != null) Done?.Invoke(path);
            }
            catch (Exception ex)
            {
                if (ex is BackupPasswordMissingException)
                {
                    if (_warnedNoPassword) return;
                    _warnedNoPassword = true;
                }
                try { Failed?.Invoke(ex.Message); } catch { }
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        });
    }

    /// <summary>Kopia teraz (przycisk w oknie). Wyjątek przy błędzie; null, gdy baza jest pusta. Nie w wątku UI.</summary>
    public string? RunNow() => RunCore();

    string? RunCore()
    {
        var s = _settings();
        if (string.IsNullOrWhiteSpace(s.BackupFolder)) throw new InvalidOperationException(L.T("Nie wybrano folderu kopii."));
        if (_store.IsLocked) throw new InvalidOperationException(L.T("Baza hostów jest zablokowana."));
        _startupPending = false;
        if (_store.Database.Hosts.Count == 0) return null;
        var secrets = _secrets();
        var quiet = secrets is VaultSecretStore v ? v.Quiet : secrets;
        var password = quiet?.Get(HostsVault.BackupSecretTarget);
        if (string.IsNullOrEmpty(password)) throw new BackupPasswordMissingException();
        var content = HostsVault.CollectFull(_store, secrets, s.BackupAllKeys);
        var path = HostsBundle.WriteBackup(s.BackupFolder!, content, password, s.BackupKeep);
        s.LastBackupUtc = _clock();
        _saveSettings();
        if (content.Unreadable.Count > 0)
            Failed?.Invoke(L.T($"Kopia zapasowa jest niepełna - nie udało się odczytać: {string.Join(", ", content.Unreadable)}. Starsze kopie zostają."));
        return path;
    }
}

public sealed class BackupPasswordMissingException()
    : Exception(L.T("Kopia zapasowa bazy hostów: brak hasła kopii. Ustaw je w oknie „Baza hostów” → Kopie zapasowe."));

/// <summary>
/// Automatyczna blokada zaszyfrowanej bazy po bezczynności. Aktywność: klawiatura i mysz w oknach programu
/// (<see cref="Touch"/>) i użycie hasła z bazy. Trwające kopiowanie z / na serwer odsuwa blokadę.
/// <see cref="Tick"/> woła zegar aplikacji (np. co 30 s) w wątku UI.
/// </summary>
public sealed class AutoLock
{
    readonly HostsStore _hosts;
    readonly Func<DateTime> _clock;
    long _lastTicks;

    public AutoLock(HostsStore hosts, Func<int> timeoutMinutes, Func<bool>? busy = null, Func<DateTime>? clock = null)
    {
        _hosts = hosts;
        TimeoutMinutes = timeoutMinutes;
        Busy = busy;
        _clock = clock ?? (() => DateTime.UtcNow);
        Touch();
    }

    public Func<int> TimeoutMinutes { get; }
    public Func<bool>? Busy { get; }

    public void Touch() => Interlocked.Exchange(ref _lastTicks, _clock().Ticks);

    public DateTime LastActivityUtc => new(Interlocked.Read(ref _lastTicks), DateTimeKind.Utc);

    /// <summary>Blokuje, jeśli minął czas bezczynności. True = zablokowano.</summary>
    public bool Tick()
    {
        if (!_hosts.IsEncrypted || _hosts.IsLocked)
        {
            Touch(); // licznik startuje od odblokowania, a nie od ostatniego ruchu przed nim
            return false;
        }
        int minutes = TimeoutMinutes();
        if (minutes <= 0) return false;
        if (Busy?.Invoke() == true)
        {
            Touch();
            return false;
        }
        if (_clock() - LastActivityUtc < TimeSpan.FromMinutes(minutes)) return false;
        _hosts.Lock();
        return true;
    }
}
