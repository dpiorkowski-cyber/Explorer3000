using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace Explorer3000.Services;

/// <summary>Klucz prywatny z folderu ~/.ssh: rodzaj, komentarz, odcisk SHA256 i czy jest chroniony hasłem.</summary>
public sealed record SshKeyInfo(string Path, string Name, string Type, string Comment, string Fingerprint, bool Encrypted, bool HasPublicFile);

/// <summary>Klucz zaszyfrowany, a pliku .pub brak: do odczytu klucza publicznego potrzebne jest hasło.</summary>
public sealed class SshKeyPassphraseRequiredException() : Exception(L.T("Klucz jest chroniony hasłem. Podaj hasło, żeby odczytać klucz publiczny."));

/// <summary>Brak programu ssh-keygen w systemie (komunikat mówi, co zainstalować).</summary>
public sealed class SshKeygenMissingException() : Exception(OperatingSystem.IsWindows()
    ? L.T("Nie znaleziono programu ssh-keygen.\n\nZainstaluj „Klient OpenSSH”: Ustawienia → System → Funkcje opcjonalne → Dodaj funkcję → Klient OpenSSH (albo w PowerShell jako administrator: Add-WindowsCapability -Online -Name OpenSSH.Client~~~~0.0.1.0).")
    : L.T($"Nie znaleziono programu ssh-keygen.\n\nZainstaluj klienta OpenSSH: {SystemPackages.Hint(SystemPackages.OpenSshClient)}"));

public enum SshKeyInstallResult { Added, AlreadyPresent }

/// <summary>
/// Klucze SSH użytkownika: lista z ~/.ssh, generowanie (systemowy ssh-keygen), import pliku klucza z ograniczeniem
/// uprawnień, klucz publiczny (z pliku .pub albo z klucza prywatnego) i dopisanie go do authorized_keys na serwerze.
/// Hasła do kluczy nigdy nie trafiają na dysk: do ssh-keygen idą przez zmienną środowiskową procesu i SSH_ASKPASS.
/// </summary>
public static partial class SshKeys
{
    /// <summary>~/.ssh (Windows: %USERPROFILE%\.ssh). Testy mogą wskazać inny folder.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");

    public static string DefaultComment => $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant();

    static readonly string[] NotKeys = { "config", "known_hosts", "known_hosts.old", "authorized_keys", "authorized_keys2", "environment" };

    // ---------------------------------------------------------- lista

    /// <summary>Klucze prywatne w ~/.ssh (pliki z nagłówkiem „BEGIN … PRIVATE KEY”), alfabetycznie.</summary>
    public static List<SshKeyInfo> List()
    {
        var list = new List<SshKeyInfo>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in Directory.EnumerateFiles(Folder))
        {
            var name = Path.GetFileName(f);
            if (name.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) || IsBackup(name) || NotKeys.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            if (Describe(f) is { } info) list.Add(info);
        }
        return list.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string? ReadSmall(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > 64 * 1024 || PathUtil.IsSpecialFile(path)) return null;
            return File.ReadAllText(path);
        }
        catch
        {
            return null;
        }
    }

    static bool IsPrivateKeyText(string text)
    {
        var first = text.TrimStart().Split('\n', 2)[0];
        return first.StartsWith("-----BEGIN ", StringComparison.Ordinal) && first.Contains("PRIVATE KEY", StringComparison.Ordinal);
    }

    /// <summary>Opis klucza prywatnego albo null, gdy plik nim nie jest.</summary>
    public static SshKeyInfo? Describe(string path)
    {
        var text = ReadSmall(path);
        if (text == null || !IsPrivateKeyText(text)) return null;
        bool encrypted = Remote.KeyNeedsPassphrase(path);
        string type = "?", comment = "", fingerprint = "";
        var pub = ReadPublicFile(path);
        byte[]? blob = null;
        if (pub is { } p)
        {
            blob = p.Blob;
            comment = p.Comment;
        }
        else if (OpenSshPublicBlob(text) is { } b)
        {
            blob = b;
            if (!encrypted) comment = TryLoad(path, null)?.Key.Comment ?? "";
        }
        else if (!encrypted && TryLoad(path, null) is { } loaded)
        {
            blob = PublicBlob(loaded);
            comment = loaded.Key.Comment ?? "";
        }
        if (blob != null)
        {
            type = TypeOf(blob);
            fingerprint = Fingerprint(blob);
        }
        else
        {
            type = PemType(text);
            fingerprint = L.T("(nieznany - klucz chroniony hasłem, brak pliku .pub)");
        }
        return new SshKeyInfo(path, Path.GetFileName(path), type, comment, fingerprint, encrypted, pub != null);
    }

    static string PemType(string text) =>
        text.Contains("BEGIN RSA", StringComparison.Ordinal) ? "RSA"
        : text.Contains("BEGIN EC", StringComparison.Ordinal) ? "ECDSA"
        : text.Contains("BEGIN DSA", StringComparison.Ordinal) ? "DSA"
        : "?";

    static PrivateKeyFile? TryLoad(string path, string? passphrase)
    {
        try { return string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, passphrase); }
        catch { return null; }
    }

    /// <summary>Klucz publiczny w formacie SSH (blob) z wczytanego klucza prywatnego.</summary>
    static byte[] PublicBlob(PrivateKeyFile key)
    {
        // Klucz RSA ma kilka algorytmów (rsa-sha2-512, rsa-sha2-256, ssh-rsa); zapis klucza zawsze jako „ssh-rsa”.
        var algs = key.HostKeyAlgorithms.ToList();
        var name = key.Key.ToString();
        var alg = algs.FirstOrDefault(a => a.Name == name) ?? algs.First();
        return alg.Data;
    }

    /// <summary>Format OpenSSH („BEGIN OPENSSH PRIVATE KEY”) trzyma klucz publiczny jawnie, także przy kluczu z hasłem.</summary>
    static byte[]? OpenSshPublicBlob(string text)
    {
        if (!text.Contains("BEGIN OPENSSH PRIVATE KEY", StringComparison.Ordinal)) return null;
        try
        {
            var b64 = string.Concat(text.Split('\n').Where(l => !l.StartsWith("-----")).Select(l => l.Trim()));
            var bytes = Convert.FromBase64String(b64);
            const string magic = "openssh-key-v1\0";
            if (bytes.Length < magic.Length || Encoding.ASCII.GetString(bytes, 0, magic.Length) != magic) return null;
            int off = magic.Length;
            ReadString(bytes, ref off); // szyfr
            ReadString(bytes, ref off); // kdf
            ReadString(bytes, ref off); // opcje kdf
            int n = ReadInt(bytes, ref off);
            if (n < 1) return null;
            return ReadString(bytes, ref off);
        }
        catch
        {
            return null;
        }
    }

    static int ReadInt(byte[] b, ref int off)
    {
        if (off + 4 > b.Length) throw new FormatException();
        int v = (b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3];
        off += 4;
        return v;
    }

    static byte[] ReadString(byte[] b, ref int off)
    {
        int len = ReadInt(b, ref off);
        if (len < 0 || off + len > b.Length) throw new FormatException();
        var s = b.AsSpan(off, len).ToArray();
        off += len;
        return s;
    }

    /// <summary>Odcisk jak w ssh-keygen -l: „SHA256:” + base64 bez dopełnienia.</summary>
    public static string Fingerprint(byte[] blob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');

    /// <summary>Rodzaj klucza do pokazania: ED25519, RSA 4096, ECDSA 256…</summary>
    public static string TypeOf(byte[] blob)
    {
        try
        {
            int off = 0;
            var name = Encoding.ASCII.GetString(ReadString(blob, ref off));
            if (name == "ssh-rsa")
            {
                ReadString(blob, ref off); // e
                var n = ReadString(blob, ref off);
                int lead = 0;
                while (lead < n.Length && n[lead] == 0) lead++;
                int bits = (n.Length - lead) * 8;
                if (lead < n.Length) for (int top = n[lead]; top < 0x80; top <<= 1) bits--;
                return $"RSA {bits}";
            }
            return name switch
            {
                "ssh-ed25519" => "ED25519",
                "ssh-dss" => "DSA",
                "ecdsa-sha2-nistp256" => "ECDSA 256",
                "ecdsa-sha2-nistp384" => "ECDSA 384",
                "ecdsa-sha2-nistp521" => "ECDSA 521",
                _ when name.StartsWith("sk-", StringComparison.Ordinal) => "FIDO " + name,
                _ => name,
            };
        }
        catch
        {
            return "?";
        }
    }

    // ---------------------------------------------------------- klucz publiczny

    /// <summary>Wiersz klucza publicznego: „typ base64 komentarz” oraz jego blob.</summary>
    public sealed record PublicKey(string Type, byte[] Blob, string Comment)
    {
        public string Line => $"{Type} {Convert.ToBase64String(Blob)}{(OneLine(Comment) is { Length: > 0 } c ? " " + c : "")}";

        // Komentarz pochodzi z obcego pliku klucza: nowa linia dopisałaby do authorized_keys na serwerze drugi klucz.
        static string OneLine(string comment) => new string(comment.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
    }

    /// <summary>Wiersz klucza publicznego (także z authorized_keys, z opcjami na początku) albo null.</summary>
    public static PublicKey? ParsePublicLine(string line)
    {
        line = line.Trim();
        if (line.Length == 0 || line.StartsWith('#')) return null;
        // Opcje na początku wiersza authorized_keys (np. from="…",no-pty) mogą zawierać spacje w cudzysłowach.
        var parts = SplitRespectingQuotes(line);
        for (int i = 0; i + 1 < parts.Count; i++)
        {
            var type = parts[i];
            if (!(type.StartsWith("ssh-", StringComparison.Ordinal) || type.StartsWith("ecdsa-", StringComparison.Ordinal) || type.StartsWith("sk-", StringComparison.Ordinal))) continue;
            try
            {
                var blob = Convert.FromBase64String(parts[i + 1]);
                int off = 0;
                if (Encoding.ASCII.GetString(ReadString(blob, ref off)) != type) continue;
                return new PublicKey(type, blob, string.Join(' ', parts.Skip(i + 2)));
            }
            catch
            {
            }
        }
        return null;
    }

    static List<string> SplitRespectingQuotes(string line)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (var ch in line)
        {
            if (ch == '"') quoted = !quoted;
            if (!quoted && (ch == ' ' || ch == '\t'))
            {
                if (sb.Length > 0) parts.Add(sb.ToString());
                sb.Clear();
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return parts;
    }

    static PublicKey? ReadPublicFile(string privatePath)
    {
        var text = ReadSmall(PublicFileOf(privatePath));
        return text == null ? null : ParsePublicLine(text.Split('\n')[0]);
    }

    /// <summary>Czy do odczytu klucza publicznego trzeba podać hasło (zaszyfrowany PEM bez pliku .pub).</summary>
    public static bool PublicKeyNeedsPassphrase(string path)
    {
        if (ReadPublicFile(path) != null) return false;
        var text = ReadSmall(path);
        if (text != null && OpenSshPublicBlob(text) != null) return false;
        return Remote.KeyNeedsPassphrase(path);
    }

    /// <summary>
    /// Klucz publiczny dla klucza prywatnego: z pliku .pub obok, z nagłówka formatu OpenSSH (bez hasła),
    /// a dla starszego formatu PEM z odszyfrowanego klucza (wtedy hasło jest potrzebne, gdy klucz je ma).
    /// </summary>
    public static PublicKey ReadPublicKey(string path, string? passphrase = null)
    {
        var text = ReadSmall(path) ?? throw new FileNotFoundException(L.T($"Nie można odczytać pliku klucza: {path}"));
        var fromHeader = OpenSshPublicBlob(text);
        var pub = ReadPublicFile(path);
        // Plik .pub pasujący do klucza prywatnego (w formacie OpenSSH da się to sprawdzić).
        if (pub != null && (fromHeader == null || fromHeader.AsSpan().SequenceEqual(pub.Blob))) return pub;
        if (fromHeader != null)
        {
            int off = 0;
            var type = Encoding.ASCII.GetString(ReadString(fromHeader, ref off));
            // Komentarz jest w zaszyfrowanej części: bez hasła zostaje nazwa pliku.
            var comment = TryLoad(path, passphrase)?.Key.Comment ?? "";
            return new PublicKey(type, fromHeader, comment.Length > 0 ? comment : Path.GetFileName(path));
        }
        if (Remote.KeyNeedsPassphrase(path) && string.IsNullOrEmpty(passphrase)) throw new SshKeyPassphraseRequiredException();
        PrivateKeyFile key;
        try
        {
            key = string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, passphrase);
        }
        catch (Exception ex) when (Remote.KeyNeedsPassphrase(path))
        {
            throw new InvalidOperationException(L.T("To hasło nie pasuje do klucza albo klucz jest w formacie, którego program nie zna."), ex);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(L.T($"Nieobsługiwany format klucza: {ex.Message}"), ex);
        }
        var blob = PublicBlob(key);
        int o = 0;
        var t = Encoding.ASCII.GetString(ReadString(blob, ref o));
        var c = key.Key.Comment;
        return new PublicKey(t, blob, string.IsNullOrWhiteSpace(c) ? Path.GetFileName(path) : c);
    }

    // ---------------------------------------------------------- import

    /// <summary>Null, gdy plik wygląda na obsługiwany klucz prywatny; inaczej powód odrzucenia.</summary>
    public static string? CheckPrivateKeyFile(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || PathUtil.IsSpecialFile(path)) return L.T("Nie ma takiego pliku.");
        if (fi.Length > 64 * 1024) return L.T("To nie jest plik klucza (jest za duży).");
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { return L.T($"Nie można odczytać pliku: {ex.Message}"); }
        if (text.TrimStart().StartsWith("PuTTY-User-Key-File", StringComparison.Ordinal))
            return L.T("To klucz w formacie PuTTY (.ppk), którego program nie obsługuje.\n\nPrzekonwertuj go w PuTTYgen: Load → Conversions → Export OpenSSH key, a potem zaimportuj zapisany plik.");
        if (ParsePublicLine(text.Split('\n')[0]) != null)
            return L.T("To klucz publiczny. Importuje się klucz prywatny (plik bez .pub).");
        if (!IsPrivateKeyText(text)) return L.T("To nie jest plik klucza prywatnego OpenSSH (brak nagłówka „BEGIN … PRIVATE KEY”).");
        return null;
    }

    /// <summary>
    /// Plik w ~/.ssh, którego import pod tą nazwą by nie oszczędził (okno pyta wtedy o zastąpienie albo inną nazwę):
    /// klucz prywatny albo sam .pub innego klucza (np. klucz z agenta, wskazany w ssh_config). Null = nazwa wolna.
    /// </summary>
    public static string? Conflict(string source, string targetName)
    {
        var target = Path.Combine(Folder, targetName);
        if (SameName(source, target)) return null;
        if (File.Exists(target)) return target;
        var pub = target + ".pub";
        return File.Exists(pub) && !SamePublicKey(pub, source) ? pub : null;
    }

    static bool SameName(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Czy plik .pub to klucz publiczny tego klucza prywatnego. False także, gdy nie da się tego sprawdzić.</summary>
    internal static bool SamePublicKey(string pubPath, string privatePath)
    {
        var text = ReadSmall(pubPath);
        if (text == null || ParsePublicLine(text.Split('\n')[0]) is not { } pub || ReadSmall(privatePath) is not { } key) return false;
        // Najpierw z samego klucza prywatnego; przy zaszyfrowanym PEM zostaje tylko .pub leżący obok niego.
        var blob = OpenSshPublicBlob(key)
            ?? (!Remote.KeyNeedsPassphrase(privatePath) && TryLoad(privatePath, null) is { } loaded ? PublicBlob(loaded) : ReadPublicFile(privatePath)?.Blob);
        return blob != null && blob.AsSpan().SequenceEqual(pub.Blob);
    }

    /// <summary>
    /// Kopiuje klucz prywatny do ~/.ssh pod podaną nazwą (razem z plikiem .pub, jeśli leży obok) i ogranicza
    /// uprawnienia do właściciela. Istniejący plik zastępuje tylko przy <paramref name="overwrite"/> - wtedy znika
    /// też .pub poprzedniego klucza, żeby „zainstaluj na serwerach” nie wgrało starego klucza publicznego.
    /// Zastępowane pliki zostają obok jako „.przed-importem” (<see cref="KeepPrevious"/>).
    /// </summary>
    public static string Import(string source, string targetName, bool overwrite) => Import(source, targetName, overwrite, out _);

    /// <param name="previous">Kopia poprzedniego klucza albo null, gdy nic nie trzeba było odkładać.</param>
    public static string Import(string source, string targetName, bool overwrite, out string? previous)
    {
        previous = null;
        if (CheckPrivateKeyFile(source) is { } problem) throw new InvalidOperationException(problem);
        if (!IsValidName(targetName)) throw new InvalidOperationException(L.T("Nieprawidłowa nazwa pliku klucza."));
        EnsureFolder();
        var target = Path.Combine(Folder, targetName);
        if (!SameName(source, target))
        {
            if (!overwrite && Conflict(source, targetName) is { } taken) throw new IOException(L.T($"Plik już istnieje: {taken}"));
            var key = File.ReadAllBytes(source);
            var old = ReadForBackup(target);
            bool unchanged = old != null && old.AsSpan().SequenceEqual(key);
            var pub = PublicFileOf(source);
            var targetPub = target + ".pub";
            bool newPub = ReadSmall(pub) != null && (overwrite || !File.Exists(targetPub));
            bool dropPub = !newPub && !unchanged && File.Exists(targetPub) && !SamePublicKey(targetPub, source);
            // Przed jakąkolwiek zmianą: to, co zniknie albo się zmieni, zostaje obok.
            bool keyChanges = old != null && !unchanged;
            bool pubChanges = dropPub || newPub && ReadForBackup(targetPub) is { } was && !was.AsSpan().SequenceEqual(File.ReadAllBytes(pub));
            previous = KeepPrevious(target, keyChanges, keyChanges || pubChanges);
            // Najpierw kopia tymczasowa z ograniczonymi uprawnieniami, potem podmiana: klucz ani na chwilę nie jest dostępny dla innych.
            var tmp = target + ".e3k-part";
            WritePrivate(tmp, key);
            File.Move(tmp, target, overwrite: true);
            if (newPub)
            {
                File.Delete(targetPub); // dowiązanie: nie piszemy przez nie do cudzego pliku
                File.Copy(pub, targetPub);
            }
            else if (dropPub) File.Delete(targetPub);
        }
        RestrictPermissions(target);
        return target;
    }

    static void WritePrivate(string path, byte[] data)
    {
        File.Delete(path); // resztka po przerwanym imporcie
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var f = new FileStream(path, options)) f.Write(data);
        RestrictPermissions(path);
    }

    // ---------------------------------------------------------- kopia klucza sprzed importu

    /// <summary>Czy to kopia sprzed importu: nie ma jej na liście kluczy i nie służy do logowania.</summary>
    public static bool IsBackup(string name) => BackupName().IsMatch(name);

    /// <summary>Plik .pub klucza; kopia sprzed importu ma go jako „nazwa.pub.przed-importem”.</summary>
    public static string PublicFileOf(string privatePath) =>
        BackupName().Match(privatePath) is { Success: true } m ? privatePath[..m.Index] + ".pub" + m.Value : privatePath + ".pub";

    /// <summary>Nazwa proponowana przy imporcie pliku; kopia (przywracanie klucza) - bez przyrostka.</summary>
    public static string ImportName(string source) => BackupName().Replace(Path.GetFileName(source), "");

    // Przyrostek jak przy hostach (hosts.json.przed-importem, z datą, gdy kopia już jest). Na końcu także pliku .pub,
    // więc ssh-copy-id ani nic innego, co szuka „*.pub”, go nie weźmie.
    [GeneratedRegex(@"\.przed-importem(-\d{4}-\d{2}-\d{2}_\d{6}(-\d+)?)?$")]
    private static partial Regex BackupName();

    /// <summary>Zawartość pliku, który import może zmienić; null, gdy go nie ma (także wiszące dowiązanie) albo to plik specjalny.</summary>
    static byte[]? ReadForBackup(string path)
    {
        if (!File.Exists(path) || PathUtil.IsSpecialFile(path)) return null;
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    /// <summary>
    /// Odkłada klucz prywatny i publiczny jako „nazwa.przed-importem” i „nazwa.pub.przed-importem” (prawa 600).
    /// Wcześniejszej kopii nie nadpisuje - wtedy obie nazwy dostają datę. Zwraca kopię klucza prywatnego (gdy odkładany
    /// był tylko .pub - jego kopię) albo null.
    /// </summary>
    internal static string? KeepPrevious(string target, bool keepKey, bool keepPublic)
    {
        var names = new[] { target, target + ".pub" };
        var files = new List<(string Path, byte[] Data)>();
        if (keepKey && ReadForBackup(names[0]) is { } key) files.Add((names[0], key));
        if (keepPublic && ReadForBackup(names[1]) is { } pub) files.Add((names[1], pub));
        if (files.Count == 0) return null;

        const string plain = ".przed-importem";
        var suffix = plain;
        for (int i = 1; ; i++)
        {
            var taken = names.Where(n => File.Exists(n + suffix) || Directory.Exists(n + suffix)).ToList();
            if (taken.Count == 0) break;
            // Te same pliki już odłożone: druga kopia niepotrzebna.
            if (taken.SequenceEqual(files.Select(f => f.Path)) && files.All(f => ReadForBackup(f.Path + suffix) is { } kept && kept.AsSpan().SequenceEqual(f.Data)))
                return files[0].Path + suffix;
            suffix = $"{plain}-{DateTime.Now:yyyy-MM-dd_HHmmss}" + (i > 1 ? $"-{i}" : "");
        }
        foreach (var (path, data) in files)
        {
            try { WritePrivate(path + suffix, data); }
            catch
            {
                try { File.Delete(path + suffix); } catch { } // urwana kopia (pełny dysk)
                throw;
            }
        }
        return files[0].Path + suffix;
    }

    public static bool IsValidName(string name) =>
        name.Length > 0 && name.Trim() == name && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        name.IndexOfAny(new[] { '/', '\\' }) < 0 && !name.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) && !IsBackup(name) &&
        !NotKeys.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Wolna nazwa w ~/.ssh: id_ed25519, id_ed25519_2, …</summary>
    public static string FreeName(string baseName = "id_ed25519")
    {
        if (!File.Exists(Path.Combine(Folder, baseName)) && !File.Exists(Path.Combine(Folder, baseName + ".pub"))) return baseName;
        for (int i = 2; ; i++)
        {
            var n = $"{baseName}_{i}";
            if (!File.Exists(Path.Combine(Folder, n)) && !File.Exists(Path.Combine(Folder, n + ".pub"))) return n;
        }
    }

    static void EnsureFolder()
    {
        if (!Directory.Exists(Folder))
        {
            Directory.CreateDirectory(Folder);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// Plik klucza tylko dla właściciela: Linux chmod 600; Windows ACL bez dziedziczenia, z pełnym dostępem
    /// wyłącznie dla bieżącego użytkownika (tego wymaga OpenSSH dla Windows).
    /// </summary>
    public static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var fi = new FileInfo(path);
            var sec = new System.Security.AccessControl.FileSecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(user,
                System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            fi.SetAccessControl(sec);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // ---------------------------------------------------------- generowanie

    /// <summary>ssh-keygen z systemu (Windows: Klient OpenSSH w System32, dalej PATH) albo null.</summary>
    public static string? FindSshKeygen()
    {
        if (OperatingSystem.IsWindows())
        {
            var sys = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh-keygen.exe");
            if (File.Exists(sys)) return sys;
        }
        var exe = OperatingSystem.IsWindows() ? "ssh-keygen.exe" : "ssh-keygen";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch
            {
            }
        }
        return !OperatingSystem.IsWindows() && File.Exists("/usr/bin/ssh-keygen") ? "/usr/bin/ssh-keygen" : null;
    }

    /// <summary>
    /// Nowy klucz ed25519 w ~/.ssh przez systemowy ssh-keygen. Hasło (opcjonalne) nie trafia do wiersza poleceń
    /// ani na dysk: ssh-keygen pobiera je przez SSH_ASKPASS z małego skryptu, który wypisuje zmienną środowiskową procesu.
    /// </summary>
    public static async Task<string> GenerateAsync(string name, string comment, string? passphrase, CancellationToken ct = default)
    {
        var keygen = FindSshKeygen() ?? throw new SshKeygenMissingException();
        if (!IsValidName(name)) throw new InvalidOperationException(L.T("Nieprawidłowa nazwa pliku klucza."));
        EnsureFolder();
        var path = Path.Combine(Folder, name);
        if (File.Exists(path) || File.Exists(path + ".pub")) throw new IOException(L.T($"Plik już istnieje: {path}"));

        var psi = new ProcessStartInfo(keygen)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-q", "-t", "ed25519", "-f", path, "-C", comment ?? "" }) psi.ArgumentList.Add(a);
        string? helperDir = null;
        try
        {
            if (string.IsNullOrEmpty(passphrase))
            {
                psi.ArgumentList.Add("-N");
                psi.ArgumentList.Add("");
            }
            else
            {
                helperDir = Path.Combine(Path.GetTempPath(), "e3k-askpass-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(helperDir);
                string helper;
                if (OperatingSystem.IsWindows())
                {
                    helper = Path.Combine(helperDir, "askpass.cmd");
                    // Opóźnione rozwijanie wypisuje wartość dosłownie (bez interpretacji &, |, %, "); strona kodowa UTF-8 dla polskich liter.
                    File.WriteAllText(helper, "@echo off\r\nchcp 65001 >nul\r\nsetlocal EnableDelayedExpansion\r\necho(!E3K_SSH_PASS!\r\n", new UTF8Encoding(false));
                }
                else
                {
                    File.SetUnixFileMode(helperDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    helper = Path.Combine(helperDir, "askpass");
                    File.WriteAllText(helper, "#!/bin/sh\nprintf '%s\\n' \"$E3K_SSH_PASS\"\n");
                    File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
                psi.Environment["SSH_ASKPASS"] = helper;
                psi.Environment["SSH_ASKPASS_REQUIRE"] = "force";
                psi.Environment["E3K_SSH_PASS"] = passphrase;
                // Bez okna graficznego (np. sesja SSH) część wersji OpenSSH pomija askpass, gdy brak DISPLAY.
                if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("DISPLAY") == null) psi.Environment["DISPLAY"] = ":0";
            }

            using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się uruchomić ssh-keygen."));
            p.StandardInput.Close();
            var stderr = p.StandardError.ReadToEndAsync(ct);
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            try
            {
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(); } catch { }
                throw;
            }
            var err = ((await stderr.ConfigureAwait(false)) + (await stdout.ConfigureAwait(false))).Trim();
            if (p.ExitCode != 0 || !File.Exists(path))
                throw new InvalidOperationException(err.Length > 0
                    ? L.T($"Program ssh-keygen zgłosił błąd:\n{err}")
                    : L.T($"Program ssh-keygen zgłosił błąd (kod {p.ExitCode}) i nie podał przyczyny."));
            // Zaszyfrowany klucz musi być zaszyfrowany: inaczej hasło nie dotarło (np. bardzo stary ssh-keygen bez SSH_ASKPASS_REQUIRE).
            if (!string.IsNullOrEmpty(passphrase) && !Remote.KeyNeedsPassphrase(path))
            {
                File.Delete(path);
                File.Delete(path + ".pub");
                throw new InvalidOperationException(L.T("ssh-keygen nie przyjął hasła (za stara wersja OpenSSH?). Klucz nie został zapisany."));
            }
            RestrictPermissions(path);
            return path;
        }
        finally
        {
            if (helperDir != null) try { Directory.Delete(helperDir, recursive: true); } catch { }
        }
    }

    // ---------------------------------------------------------- serwer

    /// <summary>Czy authorized_keys zawiera już ten klucz (porównanie typu i treści, bez komentarza i opcji).</summary>
    public static bool ContainsKey(string authorizedKeys, PublicKey key) =>
        authorizedKeys.Split('\n').Select(ParsePublicLine).Any(k => k != null && k.Type == key.Type && k.Blob.AsSpan().SequenceEqual(key.Blob));

    /// <summary>
    /// Jak ssh-copy-id: dopisuje klucz publiczny do ~/.ssh/authorized_keys na serwerze przez sesję SFTP połączenia.
    /// Brakujący folder .ssh powstaje z uprawnieniami 700, plik z 600. Klucz już obecny nie jest dopisywany drugi raz.
    /// </summary>
    /// <param name="sshFolder">Folder .ssh na serwerze; null = ~/.ssh (katalog domowy z sesji).</param>
    public static async Task<SshKeyInstallResult> InstallAsync(RemoteConnection c, PublicKey key, CancellationToken ct = default, string? sshFolder = null)
    {
        var client = await Remote.ClientAsync(c, ct).ConfigureAwait(false);
        return await InstallAsync(client, key, ct, sshFolder).ConfigureAwait(false);
    }

    /// <summary>Jak wyżej, przez gotową sesję SFTP (np. jednorazową z <see cref="Remote.ConnectOnceAsync"/>).</summary>
    public static Task<SshKeyInstallResult> InstallAsync(SftpClient client, PublicKey key, CancellationToken ct = default, string? sshFolder = null)
    {
        return Task.Run(() =>
        {
            var home = client.WorkingDirectory is { Length: > 0 } w ? w.TrimEnd('/') : "";
            var dir = sshFolder ?? (home.Length == 0 ? ".ssh" : home + "/.ssh");
            if (!client.Exists(dir))
            {
                client.CreateDirectory(dir);
                client.ChangePermissions(dir, 700);
            }
            var file = dir + "/authorized_keys";
            ct.ThrowIfCancellationRequested();
            bool exists = client.Exists(file);
            string current = exists ? client.ReadAllText(file) : "";
            if (ContainsKey(current, key)) return SshKeyInstallResult.AlreadyPresent;
            var add = (current.Length > 0 && !current.EndsWith('\n') ? "\n" : "") + key.Line + "\n";
            client.AppendAllText(file, add);
            if (!exists) client.ChangePermissions(file, 600);
            return SshKeyInstallResult.Added;
        }, ct);
    }
}
