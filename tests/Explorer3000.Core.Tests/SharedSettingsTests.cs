using Explorer3000.Models;
using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public sealed class SharedMergeTests
{
    static Dictionary<string, string> D(params (string, string)[] items) => items.ToDictionary(i => i.Item1, i => i.Item2);

    static SharedMerge.Result Run(Dictionary<string, string>? b, Dictionary<string, string> l, Dictionary<string, string> r, SharedSide? side = null) =>
        SharedMerge.Run(b, l, r, _ => true, side is { } s ? l.Keys.Concat(r.Keys).Distinct().ToDictionary(k => k, _ => s) : null);

    [Fact]
    public void Change_on_one_side_wins()
    {
        var here = Run(D(("a", "1")), D(("a", "2")), D(("a", "1")));
        Assert.Equal("2", here.Shared["a"]);
        Assert.Empty(here.Local);
        var there = Run(D(("a", "1")), D(("a", "1")), D(("a", "3")));
        Assert.Equal("3", there.Local["a"]);
        Assert.Empty(there.Conflicts);
    }

    [Fact]
    public void Removal_travels_only_when_the_other_side_did_not_change_the_item()
    {
        var removedThere = Run(D(("a", "1")), D(("a", "1")), D());
        Assert.Null(removedThere.Local["a"]);
        Assert.Empty(removedThere.Shared);
        Assert.Empty(removedThere.Conflicts);
        Assert.Equal(["a"], Run(D(("a", "1")), D(("a", "2")), D()).Waiting);
        Assert.Equal(["a"], Run(D(("a", "1")), D(), D(("a", "2"))).Waiting);
    }

    /// <summary>Dwa komputery, trzy rodzaje konfliktu: zmiana i zmiana, zmiana i usunięcie, usunięcie i zmiana.</summary>
    [Theory]
    [InlineData("2", "3")]
    [InlineData("2", null)]
    [InlineData(null, "3")]
    public void Both_changed_waits_for_the_choice_and_then_keeps_the_chosen_one(string? here, string? there)
    {
        var (b, l, r) = (D(("a", "1")), here == null ? D() : D(("a", here)), there == null ? D() : D(("a", there)));

        var waits = Run(b, l, r);
        Assert.Equal(["a"], waits.Waiting);
        Assert.Empty(waits.Local);
        Assert.Equal(there, waits.Shared.GetValueOrDefault("a"));
        Assert.Equal(["a"], Run(waits.Base, l, waits.Shared).Waiting); // następnym razem pyta znowu

        var mine = Run(b, l, r, SharedSide.Here);
        Assert.Empty(mine.Waiting);
        Assert.Empty(mine.Local);
        Assert.Equal(here, mine.Shared.GetValueOrDefault("a"));
        var other = Run(b, l, r, SharedSide.There);
        Assert.Equal(there, other.Local["a"]);
        Assert.Equal(there, other.Shared.GetValueOrDefault("a"));
        Assert.Equal(other.Shared, other.Base);
    }

    [Fact]
    public void Without_a_base_nothing_is_removed()
    {
        var r = Run(null, D(("here", "1"), ("both", "2")), D(("there", "3"), ("both", "4")));
        Assert.Equal(["both", "here", "there"], r.Shared.Keys.OrderBy(k => k));
        Assert.Equal(["both"], r.Waiting);
        Assert.Equal("4", r.Shared["both"]);
        Assert.Equal("3", r.Local["there"]);
        Assert.DoesNotContain(r.Local.Values, v => v == null);
        Assert.Equal("2", Run(null, D(("both", "2")), D(("both", "4")), SharedSide.Here).Shared["both"]);
    }

    [Fact]
    public void Unmanaged_keys_stay_as_they_are()
    {
        var r = SharedMerge.Run(D(("x", "1")), D(), D(("x", "2")), _ => false);
        Assert.Equal("2", r.Shared["x"]);
        Assert.Equal("1", r.Base["x"]);
        Assert.Empty(r.Local);
    }
}

[Collection("SyncState")] // zapis config.json i magazyn motywów zależą od zmiennej środowiskowej procesu
public sealed class SharedSettingsTests : OwnConfigFolder
{
    const string Password = "kilka zwykłych słów";

    readonly string _folder;

    public SharedSettingsTests() => _folder = Directory.CreateDirectory(Path.Combine(Root, "chmura")).FullName;

    sealed class Computer
    {
        public readonly string Dir, Home, Themes;
        public readonly HostsStore Hosts;
        public readonly AppConfig Config = new();
        readonly string _folder;

        readonly string _name;

        public Computer(string root, string name, string folder)
        {
            _name = name;
            Dir = Directory.CreateDirectory(Path.Combine(root, name, "config")).FullName;
            Home = Directory.CreateDirectory(Path.Combine(root, name, "home")).FullName;
            Themes = Path.Combine(Dir, "motywy");
            Hosts = HostsStore.Load(Dir);
            _folder = folder;
        }

        public SharedSettingsSync Sync => new(_folder, Password, Dir, _name);

        public List<ISharedSection> Sections =>
            [new SharedHosts(Hosts, Home), new SharedFavorites(Config, Home), new SharedThemes(Themes), new SharedKeys(Config), new SharedSearches(Config, Home)];

        public SharedReport Run(SharedSide? side = null)
        {
            var sync = Sync;
            var state = sync.Load();
            var plan = sync.Prepare(state, Sections);
            if (side is { } s) plan = sync.Prepare(state, Sections, plan.Conflicts.ToDictionary(c => c.Key, _ => s));
            var report = sync.Apply(plan, () => true);
            sync.Store(plan);
            return report;
        }

        public HostEntry AddHost(string name, string address, string? key = null)
        {
            var h = new HostEntry { Name = name, Address = address, User = "jan", KeyPath = key };
            Hosts.Update(db => db.Hosts.Add(h));
            return h;
        }

        public void Edit(Action<HostEntry> change) => Hosts.Update(db => change(db.Hosts[0]));

        public HostEntry Host => Assert.Single(Hosts.Database.Hosts);
    }

    Computer Pc() => new(Root, "pc", _folder);
    Computer Laptop() => new(Root, "laptop", _folder);

    /// <summary>Laptop ma własny klucz: ścieżka na PC zostaje, a reszta hosta (notatka, klucz zmieniony na PC) chodzi w obie strony.</summary>
    [Fact]
    public void Key_chosen_here_stays_on_this_computer()
    {
        var pc = Pc();
        string Key(Computer c, string name)
        {
            var path = Path.Combine(c.Home, name);
            File.WriteAllText(path, "klucz");
            return path;
        }
        var pcKey = Key(pc, "id_pc");
        pc.AddHost("NAS", "serwer-nas", pcKey);
        pc.Edit(h =>
        {
            h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Auth = RemoteAuth.Key } });
            h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, KeyPath = pcKey, Connection = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Auth = RemoteAuth.Key } });
            HostEdit.Prepare(h, null);
        });
        pc.Run();
        var laptop = Laptop();
        laptop.Run();

        var laptopKey = Key(laptop, "id_laptop");
        var before = laptop.Host.Clone();
        var edited = laptop.Host.Clone();
        Assert.False(HostKeys.ReplacesMissing(edited, before));
        edited.KeyPath = laptopKey;
        edited.Methods[1].KeyPath = laptopKey;
        edited.Notes = "z laptopa";
        HostEdit.Prepare(edited, before);
        Assert.False(HostKeys.KeepOwn(edited.Clone(), before, sharing: false));
        Assert.True(HostKeys.KeepOwn(edited, before, sharing: true));
        laptop.Hosts.Update(db => db.Hosts[0] = edited);
        laptop.Run();
        Assert.Empty(pc.Run().Waiting);

        void Keys(Computer c, string expected)
        {
            Assert.Equal(expected, c.Host.KeyPath);
            Assert.Equal([null, expected], c.Host.Methods.Select(m => m.KeyPath));
            Assert.All(c.Host.Methods, m => Assert.Equal(expected, m.Connection!.KeyPath));
        }
        Assert.Equal("z laptopa", pc.Host.Notes);
        Keys(pc, pcKey);
        Assert.Null(pc.Host.SharedKeys);

        // Nowy klucz na PC nie rusza laptopa, ale laptop zna już nową wspólną ścieżkę.
        var newKey = Key(pc, "id_nowy");
        pc.Edit(h =>
        {
            h.KeyPath = h.Methods[1].KeyPath = newKey;
            h.Notes = "z pc";
            HostEdit.Prepare(h, h.Clone());
        });
        pc.Run();
        laptop.Run();
        Keys(laptop, laptopKey);
        Assert.Equal("z pc", laptop.Host.Notes);
        Assert.Contains("id_nowy", HostKeys.SharedNote(laptop.Host, null));
        Assert.True(laptop.Run().Nothing && pc.Run().Nothing);

        // Kopia hosta i zapis na dysk pamiętają o tym tak samo.
        Assert.Equal(2, HostEdit.Duplicate(laptop.Host).SharedKeys!.Count);
        Assert.True(HostKeys.OwnHere(HostsStore.Load(laptop.Dir).Database.Hosts[0]));

        // Zdjęty ptaszek: ścieżka z laptopa idzie na wszystkie komputery.
        laptop.Edit(h => HostKeys.SetOwn(h, false, h.Clone()));
        laptop.Run();
        pc.Run();
        Keys(pc, Path.Combine(pc.Home, "id_laptop"));
    }

    /// <summary>
    /// Wspólne ustawienia przenoszą ścieżkę klucza bez pliku. Okno hosta nie dawało wtedy zapisać na laptopie nawet
    /// notatki, a wyczyszczenie klucza, żeby się udało, zabrałoby go też z drugiego komputera.
    /// </summary>
    [Fact]
    public void Host_with_a_key_from_another_computer_can_be_edited()
    {
        var pc = Pc();
        var key = Path.Combine(pc.Home, "id_nas");
        File.WriteAllText(key, "klucz");
        pc.AddHost("NAS", "serwer-nas", key);
        var ssh = new HostMethod { Kind = HostMethodKind.Files, KeyPath = key, Connection = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Auth = RemoteAuth.Key } };
        pc.Edit(h => h.Methods.Add(ssh));
        Assert.Null(HostEdit.MissingKeyNote(pc.Host.KeyPath));
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        var here = Path.Combine(laptop.Home, "id_nas");
        Assert.Equal(here, laptop.Host.KeyPath);

        Assert.NotNull(HostEdit.MissingKeyNote(laptop.Host.KeyPath));
        var before = laptop.Host.Clone();
        var edited = laptop.Host.Clone();
        edited.Notes = "z laptopa";
        HostEdit.Prepare(edited, before);
        Assert.Null(HostEdit.Problem(edited, before));
        Assert.Null(HostEdit.MethodKeyProblem(here, before.Methods[0].KeyPath));
        laptop.Hosts.Update(db => db.Hosts[0] = edited);
        laptop.Run();
        pc.Run();
        Assert.Equal(("z laptopa", key, key), (pc.Host.Notes, pc.Host.KeyPath, pc.Host.Methods[0].KeyPath));

        // Nowo wpisana ścieżka bez pliku to dalej literówka.
        edited.KeyPath = here + "x";
        Assert.Contains(here + "x", HostEdit.Problem(edited, before));
        Assert.NotNull(HostEdit.Problem(edited, null));
        Assert.NotNull(HostEdit.MethodKeyProblem(here + "x", before.Methods[0].KeyPath));
    }

    /// <summary>
    /// Niezapisana zmiana wyglądałaby po ponownym uruchomieniu jak usunięcie na tym komputerze i zniknęłaby także na drugim.
    /// </summary>
    [Theory]
    [InlineData("wyszukiwanie")]
    [InlineData("ulubione")]
    [InlineData("skróty")]
    public void Every_change_in_the_config_is_saved_before_the_state(string kind)
    {
        var pc = Pc();
        if (kind == "ulubione") pc.Config.FavoriteGroups.Add("praca");
        else if (kind == "skróty") pc.Config.KeyShortcuts[Cmd.Refresh] = ["Ctrl+E"];
        else pc.Config.SavedSearches.Add(new SavedSearch { Name = "PDF", Query = "typ:pdf", Folder = pc.Home });
        pc.Run();

        var laptop = Laptop();
        var plan = laptop.Sync.Prepare(laptop.Sync.Load(), laptop.Sections);
        Assert.Throws<SharedSettingsException>(() => laptop.Sync.Apply(plan, () => false));
    }

    [Fact]
    public void Second_computer_gets_hosts_favorites_themes_and_keys()
    {
        var pc = Pc();
        var host = pc.AddHost("NAS", "serwer-nas", Path.Combine(pc.Home, ".ssh", "id_nas"));
        var method = new HostMethod { Kind = HostMethodKind.Ssh, ApprovedCommandHash = "tylko-ten-komputer" };
        pc.Edit(h => h.Methods.Add(method));
        pc.Config.Favorites.Add(new FavoriteFile { Path = Path.Combine(pc.Home, "Dokumenty", "plan.txt"), Name = "Plan", Group = "praca" });
        pc.Config.FavoriteGroups.Add("praca");
        pc.Config.TotalCommanderKeys = true;
        pc.Config.KeyShortcuts[Cmd.Refresh] = ["Ctrl+E", "-F5"];
        pc.Config.SavedSearches.Add(new SavedSearch { Name = "Duże PDF", Query = "typ:pdf rozmiar:>10MB", Scope = 1, Folder = Path.Combine(pc.Home, "Dokumenty") });
        Directory.CreateDirectory(pc.Themes);
        var theme = ThemeFile.Export(new ColorTheme { Id = "a", Name = "Noc", Dark = { ["Window"] = "#102030" } });
        File.WriteAllBytes(Path.Combine(pc.Themes, "noc" + ThemeFile.Extension), theme);
        pc.Run();

        var laptop = Laptop();
        var report = laptop.Run();

        Assert.Equal(host.Id, laptop.Host.Id);
        Assert.Equal(Path.Combine(laptop.Home, ".ssh", "id_nas"), laptop.Host.KeyPath);
        Assert.Null(Assert.Single(laptop.Host.Methods).ApprovedCommandHash);
        var favorite = Assert.Single(laptop.Config.Favorites);
        Assert.Equal(Path.Combine(laptop.Home, "Dokumenty", "plan.txt"), favorite.Path);
        Assert.Equal("praca", favorite.Group);
        Assert.Contains("praca", laptop.Config.FavoriteGroups);
        Assert.True(laptop.Config.TotalCommanderKeys);
        Assert.Equal(["Ctrl+E", "-F5"], laptop.Config.KeyShortcuts[Cmd.Refresh]);
        var search = Assert.Single(laptop.Config.SavedSearches);
        Assert.Equal(("typ:pdf rozmiar:>10MB", 1, Path.Combine(laptop.Home, "Dokumenty")), (search.Query, search.Scope, search.Folder));
        Assert.Equal(theme, File.ReadAllBytes(Path.Combine(laptop.Themes, "noc" + ThemeFile.Extension)));
        Assert.NotEmpty(report.Changed);

        // Plik jest zaszyfrowany, a w środku nie ma niczego związanego z jednym komputerem.
        var bytes = File.ReadAllBytes(laptop.Sync.FilePath);
        Assert.True(SecureBox.IsSecureBox(bytes));
        var plain = System.Text.Encoding.UTF8.GetString(SecureBox.Decrypt(bytes, Password));
        Assert.DoesNotContain("tylko-ten-komputer", plain);
        Assert.DoesNotContain(pc.Home, plain);

        // Nic się nie zmieniło: żadnych zmian i plik zostaje ten sam (także u pierwszego, który zachował swoje zatwierdzenie).
        Assert.True(laptop.Run().Nothing);
        Assert.True(pc.Run().Nothing);
        Assert.Equal(bytes, File.ReadAllBytes(pc.Sync.FilePath));
        Assert.Equal("tylko-ten-komputer", Assert.Single(pc.Host.Methods).ApprovedCommandHash);
    }

    [Fact]
    public void Changes_and_removals_travel_both_ways()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Config.Favorites.Add(new FavoriteFile { Path = "/opt/dane/a.txt" });
        pc.Config.Favorites.Add(new FavoriteFile { Path = "/opt/dane/b.txt" });
        var method = new HostMethod { Kind = HostMethodKind.Ssh, ApprovedCommandHash = "moje" };
        pc.Edit(h => h.Methods.Add(method));
        pc.Run();
        var laptop = Laptop();
        laptop.Run();

        laptop.Edit(h => h.Name = "NAS w piwnicy");
        laptop.Config.Favorites.RemoveAt(0);
        laptop.Run();
        var report = pc.Run();

        Assert.Equal("NAS w piwnicy", pc.Host.Name);
        Assert.Equal("moje", Assert.Single(pc.Host.Methods).ApprovedCommandHash);
        Assert.Equal("/opt/dane/b.txt", Assert.Single(pc.Config.Favorites).Path);
        Assert.Single(report.Removed);
        Assert.Single(report.Changed);
    }

    /// <summary>Zgłoszenie z testów 3.0: okno nie mówiło, że plik już jest, ani że wszystko jest ustawione i działa.</summary>
    [Fact]
    public void Status_works_only_after_the_file_opened_and_was_synchronized()
    {
        var pc = Pc();
        SharedStatus Of(Computer c, string? password = Password, bool locked = false) => SharedSettingsSync.Status(_folder, password, locked, c.Dir);
        Assert.Equal(SharedHealth.Off, SharedSettingsSync.Status(null, null, false, pc.Dir).Health);
        var titles = new List<string> { Of(pc, null).Title, Of(pc).Title };
        Assert.Equal(SharedHealth.Todo, Of(pc).Health);
        pc.AddHost("NAS", "serwer-nas");
        var stamp = SharedSettingsSync.Stamp(_folder, pc.Dir);
        pc.Run();
        Assert.NotEqual(stamp, SharedSettingsSync.Stamp(_folder, pc.Dir));
        var works = Of(pc);
        Assert.Equal(SharedHealth.Works, works.Health);
        Assert.Contains(DateTime.Now.ToString("HH:"), works.Detail);

        var laptop = Laptop();
        var asks = Of(laptop, null);
        Assert.True(asks is { Health: SharedHealth.Todo, AsksPassword: true });
        var wrong = Of(laptop, "zle haslo");
        Assert.True(wrong is { Health: SharedHealth.Fails, AsksPassword: true });
        Assert.Equal(SharedHealth.Todo, Of(laptop, null, locked: true).Health);
        var ready = Of(laptop);
        Assert.Equal(SharedHealth.Todo, ready.Health);
        laptop.Run();
        Assert.Equal(SharedHealth.Works, Of(laptop).Health);

        laptop.AddHost("router", "10.0.0.1");
        laptop.Run();
        Assert.Equal("", Of(laptop).News);
        Assert.Contains("laptop", Of(pc).News); // są nowe zmiany z drugiego komputera
        Assert.DoesNotContain("laptop", Of(pc).Detail);
        Assert.Equal(SharedHealth.Works, Of(pc).Health);

        File.Move(laptop.Sync.FilePath, laptop.Sync.FilePath + "-obok");
        var missing = Of(pc);
        Assert.Equal(SharedHealth.Fails, missing.Health);
        File.WriteAllText(laptop.Sync.FilePath, "to nie jest ten plik");
        Assert.Equal(SharedHealth.Fails, Of(pc).Health);
        var gone = SharedSettingsSync.Status(Path.Combine(_folder, "nie-ma"), Password, false, pc.Dir);
        Assert.Equal(SharedHealth.Fails, gone.Health);
        titles.AddRange([works.Title, asks.Title, wrong.Title, ready.Title, missing.Title, gone.Title]);
        Assert.Equal(titles.Count, titles.Distinct().Count());
    }

    /// <summary>Program działa cały czas, a plik przynosi chmura: o każdej cudzej wersji jedno powiadomienie, o swojej żadnego.</summary>
    [Fact]
    public void Watch_tells_once_about_each_version_from_the_other_computer()
    {
        var pc = Pc();
        var watch = new SharedNewsWatch(pc.Dir);
        bool locked = false;
        // Dwa sprawdzenia: pierwsze po zmianie czeka, aż chmura skończy pisać.
        bool Told()
        {
            bool first = watch.Check(_folder, () => Password, locked);
            Assert.False(first);
            bool changed = watch.Check(_folder, () => Password, locked);
            Assert.False(watch.Check(_folder, () => Password, locked));
            Assert.Equal(TimeSpan.FromSeconds(30), watch.Next);
            return changed;
        }
        var laptop = Laptop();
        laptop.AddHost("router", "10.0.0.1");
        laptop.Run();
        Assert.False(Told()); // plik jest, ale ten komputer jeszcze nie synchronizował: to pierwsza konfiguracja
        pc.Run();
        Assert.False(Told()); // własny zapis

        laptop.Edit(h => h.Name = "router w piwnicy");
        laptop.Run();
        Assert.True(Told());
        Assert.Equal("laptop", watch.News!.Computer);
        Assert.Contains("laptop", watch.News.Title);
        File.SetLastWriteTimeUtc(pc.Sync.FilePath, DateTime.UtcNow.AddMinutes(1)); // chmura podmieniła plik na taki sam
        Assert.False(Told());
        laptop.Edit(h => h.Name = "router na strychu");
        laptop.Run();
        Assert.True(Told()); // następna wersja

        pc.Run();
        Assert.True(Told()); // zsynchronizowane: powiadomienie znika
        Assert.Null(watch.News);

        // Plik w połowie pobrany, a potem folder odłączony: cisza i bez zapominania tego, co już wiadomo.
        laptop.Edit(h => h.Name = "router");
        laptop.Run();
        var whole = File.ReadAllBytes(pc.Sync.FilePath);
        File.WriteAllBytes(pc.Sync.FilePath, whole[..(whole.Length / 2)]);
        Assert.False(Told());
        File.WriteAllBytes(pc.Sync.FilePath, whole);
        Assert.True(Told());
        Directory.Move(_folder, _folder + "-odlaczony");
        Assert.False(Told());
        Assert.NotNull(watch.News);
        Directory.Move(_folder + "-odlaczony", _folder);
        Assert.False(Told());

        // Wyłączone wspólne ustawienia: powiadomienie znika.
        Assert.False(watch.Check(null, () => null));
        Assert.True(watch.Check(null, () => null));
        Assert.Null(watch.News);
    }

    /// <summary>
    /// Hasło pliku leży w zablokowanej bazie hostów: wersji nie da się odczytać, zostaje skrót pliku. Data nie mówi nic:
    /// drugi komputer zapisał plik przed synchronizacją tutaj, a chmura dostarczyła go dopiero po niej.
    /// </summary>
    [Theory]
    [InlineData(-3600)]
    [InlineData(3600)]
    public void Watch_with_a_locked_vault_sees_a_file_of_any_age_and_does_not_repeat_after_unlocking(int age)
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        var watch = new SharedNewsWatch(pc.Dir);
        bool Told(bool locked)
        {
            Assert.False(watch.Check(_folder, () => Password, locked));
            return watch.Check(_folder, () => Password, locked);
        }
        Assert.False(Told(locked: true)); // laptop niczego nie wysłał
        File.SetLastWriteTimeUtc(pc.Sync.FilePath, DateTime.UtcNow.AddMinutes(1));
        Assert.False(Told(locked: true)); // ten sam plik z nową datą
        laptop.Edit(h => h.Name = "NAS w piwnicy");
        laptop.Run();
        File.SetLastWriteTimeUtc(pc.Sync.FilePath, DateTime.UtcNow.AddSeconds(age));
        Assert.True(Told(locked: true));
        Assert.Null(watch.News!.Computer);
        Assert.False(Told(locked: false));
        Assert.Equal("laptop", watch.News!.Computer);

        pc.Run(); // przyjęte tutaj, bez wysyłania: plik zostaje ten z laptopa
        Assert.True(Told(locked: true));
        Assert.Null(watch.News);
        Assert.Null(SharedSettingsSync.FindNews(_folder, null, pc.Dir));
    }

    /// <summary>Stan z 3.0.0 nie ma skrótu: do pierwszej synchronizacji rozstrzyga data, jak dotąd.</summary>
    [Fact]
    public void State_from_before_the_hash_goes_by_the_date()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var seen = Path.Combine(pc.Dir, "shared-seen.txt");
        File.Delete(seen);
        File.SetLastWriteTimeUtc(pc.Sync.FilePath, DateTime.UtcNow.AddHours(-1));
        Assert.Null(SharedSettingsSync.FindNews(_folder, null, pc.Dir));
        File.SetLastWriteTimeUtc(pc.Sync.FilePath, DateTime.UtcNow.AddHours(1));
        Assert.NotNull(SharedSettingsSync.FindNews(_folder, null, pc.Dir));
        pc.Run(); // bez zmian, ale skrót już jest
        Assert.True(File.Exists(seen));
        Assert.Null(SharedSettingsSync.FindNews(_folder, null, pc.Dir));
        SharedSettingsSync.Forget(pc.Dir);
        Assert.False(File.Exists(seen));
        Assert.Null(SharedSettingsSync.FindNews(_folder, null, pc.Dir));
    }

    /// <summary>Usługa powiadomień nie odpowiada, np. przy restarcie Plasmy: ta sama wersja ma wrócić, coraz rzadziej.</summary>
    [Fact]
    public void Watch_repeats_a_notification_that_was_not_shown()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        laptop.Edit(h => h.Name = "NAS w piwnicy");
        laptop.Run();
        var watch = new SharedNewsWatch(pc.Dir);
        bool Check() => watch.Check(_folder, () => Password);

        Assert.False(Check());
        Assert.True(Check());
        Assert.True(watch.NotShown()); // pierwszy raz: do dziennika
        Assert.Null(watch.News);
        Assert.Equal(TimeSpan.FromSeconds(30), watch.Next);
        Assert.True(Check());
        Assert.False(watch.NotShown()); // drugi raz z rzędu już nie
        Assert.Equal(TimeSpan.FromSeconds(60), watch.Next);
        for (int i = 0; i < 20; i++) watch.NotShown();
        Assert.Equal(TimeSpan.FromMinutes(16), watch.Next);

        Assert.True(Check());
        watch.Shown();
        Assert.Equal("laptop", watch.News!.Computer);
        Assert.Equal(TimeSpan.FromSeconds(30), watch.Next);
        Assert.False(Check()); // pokazane: bez powtarzania
        laptop.Edit(h => h.Name = "NAS na strychu");
        laptop.Run();
        Assert.False(Check());
        Assert.True(Check());
        Assert.True(watch.NotShown()); // nowa seria
        Assert.NotNull(watch.News); // na ekranie dalej jest poprzednia wersja
        pc.Run();
        Assert.False(Check());
        Assert.True(Check()); // zsynchronizowane, zanim się udało: poprzednie znika
        Assert.Null(watch.News);
    }

    /// <summary>Program chmury trzyma plik otwarty (Windows): data się nie zmieni, więc trzeba spróbować jeszcze raz.</summary>
    [Fact]
    public void Watch_returns_to_a_file_that_could_not_be_read()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        laptop.Edit(h => h.Name = "NAS w piwnicy");
        laptop.Run();
        var watch = new SharedNewsWatch(pc.Dir);
        bool Check() => watch.Check(_folder, () => Password);
        Assert.False(Check());
        using (new FileStream(pc.Sync.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.False(Check());
        Assert.Equal(TimeSpan.FromSeconds(30), watch.Next);
        Assert.True(Check());
    }

    /// <summary>Zgłoszenie z testów 3.0: przy pierwszej synchronizacji nazwy szły po przecinku w jednym bloku.</summary>
    [Fact]
    public void Result_lists_each_item_in_its_own_line_under_its_kind()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Config.Favorites.Add(new FavoriteFile { Path = "/opt/dane/a.txt" });
        pc.Config.Favorites.Add(new FavoriteFile { Path = "/opt/dane/b.txt" });
        var report = pc.Run();

        var lines = report.Details.Split('\n');
        Assert.Equal(report.Headline, lines[0]);
        Assert.Contains(report.Sent.Count.ToString(), report.Headline);
        Assert.DoesNotContain('\n', report.Headline); // pasek stanu ma jeden wiersz
        Assert.Contains($"{L.T("Wysłane:")} {L.T("hosty")} (1)", lines);
        Assert.Contains($"{L.T("Wysłane:")} {L.T("ulubione")} (2)", lines);
        Assert.Equal(report.Sent.Select(i => "  " + i.Name), lines.Where(l => l.StartsWith("  ")));
        Assert.All(lines, l => Assert.True(l.Split('„').Length <= 2, l)); // najwyżej jedna nazwa w wierszu
        Assert.Equal(pc.Run().Headline, new SharedReport().Headline);
    }

    [Fact]
    public void Same_host_added_on_both_computers_is_not_doubled()
    {
        var pc = Pc();
        var first = pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.AddHost("nas", "SERWER-NAS");
        laptop.Run();
        pc.Run();

        Assert.Equal(first.Id, laptop.Host.Id);
        Assert.Equal(first.Id, pc.Host.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Default_shortcut_set_on_a_new_computer_is_not_a_conflict(bool commander)
    {
        var pc = Pc();
        pc.Config.TotalCommanderKeys = commander;
        pc.Run();
        var laptop = Laptop();
        var report = laptop.Run();
        Assert.Empty(report.Waiting);
        Assert.Equal(commander, laptop.Config.TotalCommanderKeys);
        Assert.Equal(commander ? 1 : 0, report.Changed.Count);
        Assert.Equal(commander ? 0 : 1, report.Same);
        laptop.Config.TotalCommanderKeys = !commander; // teraz to już wybór
        Assert.Single(laptop.Run().Sent);
        pc.Run();
        Assert.Equal(!commander, pc.Config.TotalCommanderKeys);
    }

    /// <summary>Decyzja z testów 3.0: przy konflikcie program pyta, a synchronizacja przy starcie czeka na wybór.</summary>
    [Theory]
    [InlineData(SharedSide.Here, "adam")]
    [InlineData(SharedSide.There, "ola")]
    public void Conflict_waits_for_the_choice_and_keeps_the_chosen_version(SharedSide side, string user)
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();

        pc.Edit(h => h.User = "ola");
        pc.Run();
        laptop.Edit(h => h.User = "adam");
        laptop.Config.TotalCommanderKeys = true;

        // Bez pytania (start programu): reszta idzie, sporny host zostaje po obu stronach, jak był.
        var quiet = laptop.Run();
        Assert.Equal("NAS", Assert.Single(quiet.Waiting).Name.Trim('h', 'o', 's', 't', ' ', '„', '”'));
        Assert.Equal("adam", laptop.Host.User);
        Assert.Single(quiet.Sent);
        Assert.Contains("1", quiet.Headline);
        Assert.Equal(SharedHealth.Todo, SharedSettingsSync.Status(_folder, Password, false, laptop.Dir).Health);
        pc.Run();
        Assert.True(pc.Config.TotalCommanderKeys);
        Assert.Equal("ola", pc.Host.User);

        var sync = laptop.Sync;
        var plan = sync.Prepare(sync.Load(), laptop.Sections);
        var conflict = Assert.Single(plan.Conflicts);
        Assert.Equal(new SharedDifference("użytkownik", "adam", "ola"), Assert.Single(conflict.Differences)); // adres jest ten sam, więc tabela go pomija
        Assert.False(conflict.RemovedHere || conflict.RemovedThere);

        var before = File.ReadAllBytes(sync.FilePath);
        var report = laptop.Run(side);
        Assert.Empty(report.Waiting);
        Assert.Equal(user, laptop.Host.User);
        if (side == SharedSide.Here) Assert.Equal(before, File.ReadAllBytes(sync.PreviousPath));
        Assert.Equal(SharedHealth.Works, SharedSettingsSync.Status(_folder, Password, false, laptop.Dir).Health);
        pc.Run();
        Assert.Equal(user, pc.Host.User);
    }

    [Fact]
    public void Item_removed_here_and_changed_there_asks_too()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        pc.Edit(h => h.Notes = "nowy adres");
        pc.Run();
        laptop.Hosts.Update(db => db.Hosts.Clear());

        var sync = laptop.Sync;
        var conflict = Assert.Single(sync.Prepare(sync.Load(), laptop.Sections).Conflicts);
        Assert.True(conflict.RemovedHere && !conflict.RemovedThere);
        Assert.Contains(new SharedDifference("adres", "", "serwer-nas"), conflict.Differences); // drugiej wersji nie ma, więc opis jest cały
        laptop.Run(SharedSide.Here);
        pc.Run();
        Assert.Empty(pc.Hosts.Database.Hosts);
    }

    /// <summary>
    /// Oba komputery zapisały plik, zanim chmura go przesłała: pod zwykłą nazwą zostaje jeden, drugi dostaje dopisek w nazwie.
    /// Zmiana z odrzuconego pliku wraca przy następnej synchronizacji jego komputera.
    /// </summary>
    [Fact]
    public void Change_from_the_file_dropped_by_the_cloud_comes_back()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        var common = File.ReadAllBytes(pc.Sync.FilePath);

        pc.AddHost("drukarka", "10.0.0.9");
        pc.Edit(h => h.User = "ola");
        pc.Run();
        File.Move(pc.Sync.FilePath, pc.Sync.FilePath + ".conflict1");
        File.WriteAllBytes(laptop.Sync.FilePath, common); // laptop nie widział jeszcze zapisu z pc
        laptop.AddHost("router", "10.0.0.1");
        laptop.Run();

        var report = pc.Run();
        Assert.Empty(report.Removed);
        Assert.Empty(report.Waiting); // zmienił tylko pc, więc nie ma o co pytać
        Assert.Equal(["NAS", "drukarka", "router"], pc.Hosts.Database.Hosts.Select(h => h.Name).Order(StringComparer.Ordinal));
        Assert.Equal("ola", pc.Hosts.Database.Hosts.Single(h => h.Name == "NAS").User);
        laptop.Run();
        Assert.Equal(["NAS", "drukarka", "router"], laptop.Hosts.Database.Hosts.Select(h => h.Name).Order(StringComparer.Ordinal));
        Assert.Equal("ola", laptop.Hosts.Database.Hosts.Single(h => h.Name == "NAS").User);
    }

    [Fact]
    public void Removing_most_items_needs_a_confirmation()
    {
        var pc = Pc();
        for (int i = 1; i <= 4; i++) pc.AddHost($"host {i}", $"10.0.0.{i}");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();

        pc.Hosts.Update(db => db.Hosts.Clear()); // np. skasowany plik bazy
        var sync = pc.Sync;
        Assert.Equal(4, sync.Prepare(sync.Load(), pc.Sections).MassDelete.Count);

        pc.Run(); // użytkownik potwierdził
        sync = laptop.Sync;
        Assert.Equal(4, sync.Prepare(sync.Load(), laptop.Sections).MassDelete.Count);
    }

    [Fact]
    public void Older_file_restored_in_the_folder_removes_nothing()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var old = File.ReadAllBytes(pc.Sync.FilePath);
        pc.AddHost("drukarka", "10.0.0.9");
        pc.Run();

        File.WriteAllBytes(pc.Sync.FilePath, old);
        var report = pc.Run();

        Assert.Equal(2, pc.Hosts.Database.Hosts.Count);
        Assert.Empty(report.Removed);
        var laptop = Laptop();
        laptop.Run();
        Assert.Equal(2, laptop.Hosts.Database.Hosts.Count);
    }

    [Fact]
    public void Locked_hosts_are_skipped_and_stay_in_the_file()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        laptop.Hosts.SetPassword(Password);
        laptop.Hosts.Lock();
        laptop.Config.TotalCommanderKeys = true;

        var report = laptop.Run();

        Assert.Single(report.Skipped);
        pc.Run();
        Assert.True(pc.Config.TotalCommanderKeys);
        Assert.Single(pc.Hosts.Database.Hosts);
    }

    [Fact]
    public void Only_backup_copy_of_a_favorite_is_not_deleted()
    {
        var pc = Pc();
        var file = Path.Combine(pc.Home, "klucz.txt");
        File.WriteAllText(file, "treść");
        pc.Config.Favorites.Add(new FavoriteFile { Path = file });
        FavoritesStore.SetKeepCopy(pc.Config.Favorites[0], true);
        pc.Run();
        var laptop = Laptop();
        laptop.Run();
        File.Delete(file);
        laptop.Config.Favorites.Clear();
        laptop.Run();

        var report = pc.Run();

        var kept = Assert.Single(pc.Config.Favorites);
        Assert.Equal(FavoriteSource.Backup, FavoritesStore.SourceOf(kept));
        Assert.Single(report.NotApplied);
    }

    [Fact]
    public void Wrong_password_missing_folder_and_concurrent_write_are_reported()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        pc.Run();
        Assert.Throws<WrongPasswordException>(() => new SharedSettingsSync(_folder, "inne hasło", pc.Dir).Load());
        Assert.Throws<SharedSettingsException>(() => new SharedSettingsSync(Path.Combine(_folder, "brak"), Password, pc.Dir).Load());

        var laptop = Laptop();
        var sync = laptop.Sync;
        var plan = sync.Prepare(sync.Load(), laptop.Sections);
        pc.Edit(h => h.User = "ola");
        pc.Run();
        sync.Apply(plan, () => true);
        var written = File.ReadAllBytes(sync.FilePath);
        Assert.Throws<SharedSettingsException>(() => sync.Store(plan));
        Assert.Equal(written, File.ReadAllBytes(sync.FilePath));
        laptop.Run(SharedSide.There);
        Assert.Equal("ola", laptop.Hosts.Database.Hosts.Single(h => h.Name == "NAS").User);
    }

    [Fact]
    public void Missing_file_after_an_earlier_sync_is_flagged()
    {
        var pc = Pc();
        pc.AddHost("NAS", "serwer-nas");
        Assert.False(pc.Sync.Load().FileMissing);
        pc.Run();
        File.Delete(pc.Sync.FilePath);
        Assert.True(pc.Sync.Load().FileMissing);
        pc.Run();
        Assert.Single(pc.Hosts.Database.Hosts);
        Assert.True(File.Exists(pc.Sync.FilePath));
    }

    [Fact]
    public void Failed_save_of_settings_leaves_the_shared_file_alone()
    {
        var pc = Pc();
        pc.Config.TotalCommanderKeys = true;
        pc.Run();
        var laptop = Laptop();
        var sync = laptop.Sync;
        var plan = sync.Prepare(sync.Load(), laptop.Sections);
        Assert.Throws<SharedSettingsException>(() => sync.Apply(plan, () => false));
        Assert.Throws<InvalidOperationException>(() => sync.Store(plan));
    }

    [Fact]
    public void Theme_name_cannot_leave_the_theme_folder()
    {
        var themes = new SharedThemes(Path.Combine(Root, "motywy-test"));
        var failed = themes.Apply(new Dictionary<string, string?> { ["theme/../x" + ThemeFile.Extension] = "\"{}\"" });
        Assert.Single(failed);
        Assert.False(File.Exists(Path.Combine(Root, "x" + ThemeFile.Extension)));
    }
}
