using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Rewizja 2026-12: baza hostów i hasła - przerwane zapisy, blokada w trakcie
/// operacji, eksport, import i kopie. Wyłącznie dane testowe w folderze tymczasowym.
/// </summary>
public sealed class AuditSecretsTests : IDisposable
{
    const string Target = "explorer3000/sftp/jan@nas.local:22";
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audyt-").FullName;

    public void Dispose()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.GetDirectories(_root, "*", SearchOption.AllDirectories))
                    File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_root, true);
        }
        catch { }
    }

    string NewDir() => Directory.CreateDirectory(Path.Combine(_root, "d-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    static HostEntry Host(string name) => new() { Name = name, Address = name + ".local", User = "jan" };

    /// <summary>Baza z jednym hostem; z hasłem głównym także z jednym zapisanym hasłem.</summary>
    HostsStore NewStore(out string dir, string? master = null)
    {
        dir = NewDir();
        var s = HostsStore.Load(dir);
        s.Update(db => db.Hosts.Add(Host("nas")));
        if (master != null)
        {
            s.SetPassword(master);
            s.SetSecret(Target, "jan", "tajne");
        }
        return s;
    }

    static bool TryUnlock(HostsStore s, string password)
    {
        try
        {
            s.Unlock(password);
            return true;
        }
        catch (WrongPasswordException)
        {
            return false;
        }
    }

    /// <summary>Folder bez prawa zapisu (jak pełny dysk albo system plików tylko do odczytu). Testy nie idą jako root.</summary>
    static IDisposable NoWrites(string dir)
    {
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Restore(() => File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
    }

    sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    // ================================================================ hasło główne

    [Fact]
    public void Lock_during_password_change_does_not_write_an_empty_database()
    {
        var s = NewStore(out var dir, "stare-haslo");

        // Argon2 trwa ułamek sekundy - w tym czasie bazę blokuje np. wygaszacz ekranu.
        var change = Task.Run(() => s.SetPassword("nowe-haslo"));
        Thread.Sleep(30);
        s.Lock();
        try { change.Wait(); }
        catch (AggregateException) { } // odmowa zmiany jest w porządku, utrata danych nie

        var r = HostsStore.Load(dir);
        Assert.True(TryUnlock(r, "nowe-haslo") || TryUnlock(r, "stare-haslo"));
        Assert.Single(r.Database.Hosts);
        Assert.Equal("tajne", r.GetSecret(Target));
    }

    [Fact]
    public void Failed_password_change_keeps_the_old_password()
    {
        if (OperatingSystem.IsWindows()) return;
        var s = NewStore(out var dir, "stare-haslo");

        using (NoWrites(dir))
            Assert.ThrowsAny<Exception>(() => s.SetPassword("nowe-haslo"));

        // Użytkownik widział błąd, więc liczy się stare hasło - także po następnym zwykłym zapisie.
        s.Update(db => db.Hosts.Add(Host("drugi")));
        var r = HostsStore.Load(dir);
        Assert.True(TryUnlock(r, "stare-haslo"));
        Assert.Equal(2, r.Database.Hosts.Count);
        Assert.Equal("tajne", r.GetSecret(Target));
    }

    [Fact]
    public void Failed_enabling_of_master_password_leaves_plain_database()
    {
        if (OperatingSystem.IsWindows()) return;
        var s = NewStore(out var dir);

        using (NoWrites(dir))
            Assert.ThrowsAny<Exception>(() => s.SetPassword("haslo"));

        Assert.False(s.IsEncrypted);
        s.Update(db => db.Hosts.Add(Host("drugi")));
        var r = HostsStore.Load(dir);
        Assert.False(r.IsEncrypted);
        Assert.Equal(2, r.Database.Hosts.Count);
    }

    [Fact]
    public void Failed_disabling_of_master_password_keeps_the_secrets()
    {
        if (OperatingSystem.IsWindows()) return;
        var s = NewStore(out var dir, "haslo");

        using (NoWrites(dir))
            Assert.ThrowsAny<Exception>(() => s.RemovePassword());

        Assert.True(s.IsEncrypted);
        Assert.Equal("tajne", s.GetSecret(Target));
        s.Update(db => db.Hosts.Add(Host("drugi")));
        var r = HostsStore.Load(dir);
        Assert.True(r.IsEncrypted);
        Assert.True(TryUnlock(r, "haslo"));
        Assert.Equal(2, r.Database.Hosts.Count);
        Assert.Equal("tajne", r.GetSecret(Target));
    }

    [Fact]
    public void Enabling_master_password_stops_when_a_system_secret_cannot_be_read()
    {
        var s = NewStore(out var dir);
        var system = new LockedKeyring(Target);
        var vault = new VaultSecretStore(s, system);

        Assert.ThrowsAny<Exception>(() => vault.EnablePassword("haslo", new[] { (Target, "jan") }));

        Assert.False(s.IsEncrypted); // nic się nie zmieniło - hasło nie „zniknęło” z programu
        Assert.False(File.Exists(Path.Combine(dir, "hosts.e3k")));
        Assert.Equal(0, system.Deleted);
    }

    /// <summary>Zablokowany pęk kluczy: wpis istnieje, ale hasła nie da się odczytać.</summary>
    sealed class LockedKeyring(string target) : ISecretStore
    {
        public int Deleted;
        public string? Get(string t) => null;
        public bool Exists(string t) => t.Equals(target, StringComparison.OrdinalIgnoreCase);
        public void Set(string t, string user, string secret) { }
        public void Delete(string t) => Deleted++;
    }

    // ================================================================ eksport i kopie zapasowe

    /// <summary>Magazyn, który przy pierwszym odczycie blokuje bazę (wygaszacz ekranu w trakcie zbierania kopii).</summary>
    sealed class LocksOnRead(HostsStore store) : ISecretStore
    {
        public string? Get(string target) { store.Lock(); return null; }
        public void Set(string target, string user, string secret) { }
        public void Delete(string target) { }
    }

    static HostEntry SshHost(string name, string? key = null)
    {
        var h = Host(name);
        h.KeyPath = key;
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Rdp });
        return h;
    }

    [Fact]
    public void Full_copy_of_a_locked_database_is_refused()
    {
        var s = NewStore(out _, "haslo");
        s.Lock();
        Assert.ThrowsAny<Exception>(() => HostsVault.CollectFull(s, null, allKeys: false));
    }

    [Fact]
    public void Full_copy_is_refused_when_the_database_locks_in_the_middle()
    {
        var s = NewStore(out _, "haslo");
        s.Update(db => db.Hosts.Add(SshHost("pulpit")));
        Assert.ThrowsAny<Exception>(() => HostsVault.CollectFull(s, new LocksOnRead(s), allKeys: false));
    }

    static string Backup(string folder, HostsBundleContent content, int keep = 1)
    {
        Thread.Sleep(1100); // nazwy kopii co do sekundy
        return HostsBundle.WriteBackup(folder, content, "h", keep);
    }

    [Fact]
    public void Automatic_pruning_leaves_manual_exports_alone()
    {
        var folder = NewDir();
        // Domyślna nazwa eksportu z okna i kopia, którą użytkownik sam nazwał.
        var manual = Path.Combine(folder, "explorer3000-hosty-2020-01-01.e3kbak");
        var renamed = Path.Combine(folder, "explorer3000-hosty-2020-01-01_101010 przed zmianami.e3kbak");
        File.WriteAllText(manual, "x");
        File.WriteAllText(renamed, "x");
        var old = Path.Combine(folder, "explorer3000-hosty-2020-01-01_101010.e3kbak");
        File.WriteAllText(old, "x");

        var path = Backup(folder, new HostsBundleContent { Hosts = new HostsDatabase() });

        Assert.True(File.Exists(manual));
        Assert.True(File.Exists(renamed));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void Backup_missing_a_password_does_not_push_out_complete_ones()
    {
        var dir = NewDir();
        var s = HostsStore.Load(dir);
        s.Update(db => db.Hosts.Add(SshHost("pulpit")));
        var folder = NewDir();
        var old = Path.Combine(folder, "explorer3000-hosty-2020-01-01_101010.e3kbak");
        File.WriteAllText(old, "dobra kopia");
        var target = s.Database.Hosts[0].SecretTarget(s.Database.Hosts[0].Methods[0]);

        var content = HostsVault.CollectFull(s, new LockedKeyring(target), allKeys: false);
        Backup(folder, content);

        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Unreadable_key_file_does_not_stop_the_export()
    {
        if (OperatingSystem.IsWindows()) return;
        var key = Path.Combine(NewDir(), "id_root");
        File.WriteAllText(key, "-----BEGIN OPENSSH PRIVATE KEY-----");
        File.SetUnixFileMode(key, UnixFileMode.None);
        var s = NewStore(out _);
        s.Update(db => db.Hosts.Add(SshHost("z-kluczem", key)));

        var content = HostsVault.CollectFull(s, new MemSecretStore(), allKeys: false);

        Assert.Equal(2, content.Hosts!.Hosts.Count);
        Assert.Empty(content.Keys);
    }

    // ================================================================ import

    static string PrivateKey(string mark) => $"-----BEGIN OPENSSH PRIVATE KEY-----\n{mark}\n-----END OPENSSH PRIVATE KEY-----\n";

    string WriteKey(string mark, string name = "id_ed25519")
    {
        var path = Path.Combine(NewDir(), name);
        File.WriteAllText(path, PrivateKey(mark));
        return path;
    }

    static HostsImport Imported(HostsBundleContent content) => new()
    {
        SourcePath = "test",
        Encrypted = true,
        Content = HostsBundle.Decrypt(HostsBundle.Encrypt(content, "h"), "h"),
    };

    [Fact]
    public void Two_keys_with_the_same_file_name_stay_two_keys()
    {
        var source = NewStore(out _);
        source.Update(db =>
        {
            db.Hosts.Add(SshHost("pierwszy", WriteKey("jeden")));
            db.Hosts.Add(SshHost("drugi", WriteKey("dwa")));
        });
        var content = HostsVault.CollectFull(source, new MemSecretStore(), allKeys: false);
        var target = HostsStore.Load(NewDir());
        var ssh = NewDir();

        HostsVault.Apply(target, new MemSecretStore(), Imported(content), DuplicatePolicy.Skip, ssh, Array.Empty<string>());

        foreach (var (host, mark) in new[] { ("pierwszy", "jeden"), ("drugi", "dwa") })
        {
            var path = target.Database.Hosts.Single(h => h.Name == host).KeyPath!;
            Assert.Equal(ssh, Path.GetDirectoryName(path));
            Assert.Equal(PrivateKey(mark), File.ReadAllText(path));
        }
    }

    [Fact]
    public void Key_paths_from_windows_are_remapped_on_import()
    {
        var content = new HostsBundleContent
        {
            Hosts = new HostsDatabase { Hosts = { SshHost("win", @"C:\Users\jan\.ssh\id_ed25519") } },
            Keys = { new BundleKey("id_ed25519", PrivateKey("w"), null) },
        };
        var target = HostsStore.Load(NewDir());
        var ssh = NewDir();

        HostsVault.Apply(target, null, Imported(content), DuplicatePolicy.Skip, ssh, Array.Empty<string>());

        Assert.Equal(Path.Combine(ssh, "id_ed25519"), target.Database.Hosts.Single().KeyPath);
    }

    [Fact]
    public void Imported_keys_cannot_replace_ssh_configuration()
    {
        var names = new[] { "config", "authorized_keys", "AUTHORIZED_KEYS2", "known_hosts", "rc", "environment", ".bashrc", "id_x.pub", @"..\..\config" };
        var content = new HostsBundleContent { Hosts = new HostsDatabase(), Keys = names.Select(n => new BundleKey(n, "ProxyCommand zle", "zle")).ToList() };
        content.Keys.Add(new BundleKey("id_dobry", PrivateKey("d"), "ssh-ed25519 nowy"));
        var ssh = NewDir();
        File.WriteAllText(Path.Combine(ssh, "id_dobry.pub"), "ssh-ed25519 moj");

        HostsVault.Apply(HostsStore.Load(NewDir()), null, Imported(content), DuplicatePolicy.Skip, ssh, Array.Empty<string>());

        Assert.Equal(new[] { "id_dobry", "id_dobry.pub" }, Directory.GetFiles(ssh).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("ssh-ed25519 moj", File.ReadAllText(Path.Combine(ssh, "id_dobry.pub")));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(ssh, "id_dobry")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("haslo")]
    public void Database_from_before_the_import_can_be_brought_back(string? master)
    {
        var s = NewStore(out var dir, master);
        var content = new HostsBundleContent { Hosts = new HostsDatabase { Hosts = { Host("obcy") } } };

        var summary = HostsVault.Apply(s, null, Imported(content), DuplicatePolicy.Replace, NewDir(), Array.Empty<string>());
        Assert.Equal(2, s.Database.Hosts.Count);

        // Zamiana pliku na kopię sprzed importu = stan sprzed importu.
        Assert.NotNull(summary.PreviousCopy);
        File.Copy(summary.PreviousCopy!, s.CurrentPath, overwrite: true);
        var r = HostsStore.Load(dir);
        if (master != null) r.Unlock(master);
        Assert.Equal("nas", Assert.Single(r.Database.Hosts).Name);
    }

    [Fact]
    public void Damaged_entries_in_a_copy_are_skipped()
    {
        var json = """{"Version":1,"App":"Explorer3000","Hosts":{"Hosts":[null,{"Address":"a","Methods":null}]},"Secrets":[null,{"Target":null}],"Keys":[null,{"FileName":null},{"FileName":"id_a","PrivateKey":null}]}""";
        var c = HostsBundle.Decrypt(SecureBox.Encrypt(System.Text.Encoding.UTF8.GetBytes(json), "h"), "h");

        HostsVault.Apply(HostsStore.Load(NewDir()), new MemSecretStore(), new HostsImport { SourcePath = "x", Encrypted = true, Content = c },
            DuplicatePolicy.Skip, NewDir(), Array.Empty<string>());

        Assert.Single(c.Hosts!.Hosts);
        Assert.Empty(c.Secrets);
        Assert.Empty(c.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switching_login_keeps_the_secret_another_host_still_uses(bool toKey)
    {
        static HostEntry SftpHost(string name, RemoteAuth auth) => new()
        {
            Name = name, Address = "nas.local", User = "jan",
            Methods =
            {
                new HostMethod
                {
                    Kind = HostMethodKind.Files,
                    Connection = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Host = "nas.local", Port = 22, User = "jan", Auth = auth, KeyPath = auth == RemoteAuth.Key ? "/k/id" : null },
                },
            },
        };
        var auth = toKey ? RemoteAuth.Password : RemoteAuth.Key;
        var first = SftpHost("pierwszy", auth);
        var copy = SftpHost("kopia", auth);
        var db = new HostsDatabase { Hosts = { first, copy } };

        var result = toKey
            ? SshKeyBatch.SwitchToKey(db, new[] { SshKeyTarget.For(first)! }, "/k/nowy")
            : SshKeyBatch.SwitchToPassword(db, first.Id);

        Assert.Single(result.Changed);
        Assert.Empty(result.SecretTargets);
    }

    [Fact]
    public void Damaged_secrets_file_is_kept_before_it_is_written_again()
    {
        var path = Path.Combine(NewDir(), "secrets.json");
        Assert.Empty(SafeFile.ReadForUpdate<string>(path));
        File.WriteAllText(path, "{\"a\":\"1\"}");
        Assert.Equal("1", SafeFile.ReadForUpdate<string>(path)["a"]);

        File.WriteAllText(path, "{\"a\":\"1");
        Assert.Empty(SafeFile.ReadForUpdate<string>(path));
        Assert.Equal("{\"a\":\"1", File.ReadAllText(path + ".broken"));

        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, UnixFileMode.None);
        try { Assert.ThrowsAny<Exception>(() => SafeFile.ReadForUpdate<string>(path)); }
        finally { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
    }
}
