using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja „hosty i okna”: błędy, które dało się przenieść do Core (numery z raportu audytu).</summary>
public sealed class HostyOknaTests
{
    // ---------------------------------------------------------- dwa starty programu naraz

    [Fact]
    public void SecondStart_WaitsForSlowlyStartingWindow_InsteadOfOpeningAnotherOne()
    {
        var id = "e3k-t-" + Guid.NewGuid().ToString("N")[..8];
        var received = new System.Collections.Concurrent.BlockingCollection<string>();
        // Pierwszy program ma już blokadę, ale okno (i potok) powstaje dopiero po kilku sekundach - np. zimny start.
        // Osobne wątki: Task.Run i Task.Delay czekały na wolny wątek puli, a gdy inne testy ją blokowały, okno
        // powstawało dopiero po limicie 20 s i test padał, choć program działał dobrze.
        bool sent = false;
        var sender = new Thread(() => sent = SingleInstance.HandOver(() => SingleInstance.SendTo(id, "/home/a"), () => false, TimeSpan.FromSeconds(20)));
        var window = new Thread(() =>
        {
            Thread.Sleep(3500);
            SingleInstance.StartServer(id, received.Add);
        });
        sender.Start();
        window.Start();
        sender.Join();
        Assert.True(sent, "drugi start nie doczekał się okna i otworzyłby własne (dwa programy, jeden config.json)");
        // Potok .NET przyjmuje połączenie na wątku puli. Dokładamy ich tyle, ile zadań czeka, zamiast wydłużać limit.
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(ThreadPool.ThreadCount + (int)ThreadPool.PendingWorkItemCount + 2, io);
        try
        {
            Assert.True(received.TryTake(out var message, TimeSpan.FromSeconds(10)), "okno nie odebrało ścieżki");
            Assert.Equal("/home/a", message);
        }
        finally { ThreadPool.SetMinThreads(workers, io); }
    }

    [Fact]
    public void SecondStart_TakesOver_WhenTheFirstProgramIsJustClosing()
    {
        // Okno już zniknęło, a program jeszcze kończył pracę: po zwolnieniu blokady startujemy od razu, nie po 20 s.
        var id = "e3k-t-" + Guid.NewGuid().ToString("N")[..8];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(SingleInstance.HandOver(() => SingleInstance.SendTo(id, ""), () => sw.Elapsed > TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(20)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), $"czekał {sw.Elapsed.TotalSeconds:0} s");
    }

    // ---------------------------------------------------------- polecenia przed / po

    [Fact]
    public void Hook_WithBackgroundChildHoldingOutput_DoesNotHangTheRun()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Skrypt kończy się od razu, ale zostawia program w tle, który dziedziczy wyjście (np. demon po „systemctl”).
        var hook = new SyncHook { Program = "/bin/sh", Arguments = "-c 'sleep 20 & echo gotowe'" };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var run = SyncHooks.Run(hook, new SyncJob { Id = "j", Name = "J" }, true, null, default, TimeSpan.FromSeconds(1));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"przebieg czekał {sw.Elapsed.TotalSeconds:0} s na program w tle, mimo limitu czasu");
        Assert.True(run.Ok, run.Describe(true));
        Assert.Equal("gotowe", run.Output);
    }

    // ---------------------------------------------------------- ~/.ssh/config

    [Fact]
    public void SshConfig_IdentityFile_TokensAndVariablesAreExpanded()
    {
        // ssh -G wypisuje IdentityFile tak, jak w konfiguracji: „%d”, „%h”, „%r” i „${ZMIENNA}” rozwija dopiero przy łączeniu.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var keys = Path.Combine(Path.GetTempPath(), "e3k-klucze");
        Environment.SetEnvironmentVariable("E3K_TEST_KLUCZE", keys);
        var info = SshConfig.Parse("hostname serwer.lan\nuser jan\nport 2200\n" +
            "identityfile %d/.ssh/id_%h_%r\nidentityfile ${E3K_TEST_KLUCZE}/k_%n_%p_%%\nidentityfile ${E3K_TEST_BRAK}/x\n", "nas");
        Assert.Equal(new[] { home + "/.ssh/id_serwer.lan_jan", keys + "/k_nas_2200_%", "${E3K_TEST_BRAK}/x" }, info.IdentityFiles);
    }

    [Theory]
    [InlineData("nas", true)]
    [InlineData("jan.example.com", true)]
    [InlineData("fe80::1%eth0", true)]
    [InlineData("-oProxyCommand=x", false)]
    [InlineData("x&calc", false)]
    [InlineData("x$(id)", false)]
    [InlineData("x`id`", false)]
    [InlineData("a b", false)]
    public void SshConfig_AddressWithShellCharacters_IsNotPassedToSsh(string host, bool ok) => Assert.Equal(ok, SshConfig.CanAsk(host));
}

/// <summary>Rewizja „hosty i okna”: dysk celu synchronizacji (udawany odczyt dysku jest wspólny dla procesu).</summary>
[Collection("SyncState")]
public sealed class HostyOknaTargetTests : SyncTestBase
{
    [Fact]
    public void MountPoint_WithPolishLetters_IsReadCorrectly_AndOldRecordStillMatches()
    {
        // findmnt -P pisze bajty UTF-8 jako \xHH (sprawdzone: util-linux 2.42, każda lokalizacja).
        var v = SystemVolumeProbe.ParseFindmnt("UUID=\"\" TARGET=\"/run/media/ja/Zdj\\xc4\\x99cia\\x20\\xc5\\x81\" FSTYPE=\"fuse.sshfs\"");
        Assert.Equal("/run/media/ja/Zdjęcia Ł", v?.Mount);

        // Zadanie zapisane wcześniej ma punkt montowania odczytany litera po literze - to nadal ten sam dysk.
        var target = Dir("cel");
        Volumes.Uuid = null;
        Volumes.Mount = "/run/media/ja/Zdjęcia Ł";
        var old = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(Volumes.Mount));
        Assert.NotEqual(Volumes.Mount, old);
        Assert.Null(SyncTargets.Check(target, new SyncTargetIdentity { Mount = old }, null, interactive: false));
        Assert.Null(SyncTargets.Check(target, null, new VolumeInfo(null, old), interactive: false));
        Assert.NotNull(SyncTargets.Check(target, new SyncTargetIdentity { Mount = "/run/media/ja/Inny" }, null, interactive: false));
    }
}
