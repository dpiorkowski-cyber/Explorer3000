using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Explorer3000.Android.Services;
using Explorer3000.Android.Ui;
using Explorer3000.Services;

namespace Explorer3000.Android;

/// <summary>Aplikacja Avalonia na Androidzie.</summary>
public sealed class App : Avalonia.Application
{
    /// <summary>Powrót do programu (z ustawień, z okna uprawnień, z innej aplikacji) - w wątku UI.</summary>
    public static event Action? Resumed;

    public static void RaiseResumed() => Dispatcher.UIThread.Post(() => Resumed?.Invoke());

    /// <summary>Baza hostów (hosts.json w folderze konfiguracji - ten sam format co na desktopie).</summary>
    public static HostsStore Hosts { get; private set; } = null!;

    /// <summary>Zmiana bazy hostów (w wątku UI).</summary>
    public static event Action? HostsChanged;

    public override void Initialize()
    {
        // Akcent jak w wersjach desktopowych.
        Styles.Add(new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse("#007063") },
                [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#12907F") },
            },
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ConfigService.InitLanguage(); // przed pierwszym tekstem, jak na desktopie
        InitRemote();

        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MainView();

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Serwery: baza hostów, hasła w Android Keystore, pytania (klucz, certyfikat, hasło) w oknach.</summary>
    static void InitRemote()
    {
        Hosts = HostsStore.Load();
        Hosts.Changed += () => Dispatcher.UIThread.Post(() => HostsChanged?.Invoke());
        Remote.Secrets = new KeystoreSecretStore();
        Explorer3000.Services.Sharing.ShareManager.Secrets = Remote.Secrets;
        PhoneShares.Init();
        try { PhoneSync.Reconcile(); } catch { } // harmonogram systemu zgodny z listą zadań
        Remote.Connections = () => PhoneServers.All(Hosts);
        Remote.ConnectionChanged = _ => Dispatcher.UIThread.Post(() =>
        {
            if (Hosts.IsLocked) return;
            try { Hosts.Save(); }
            catch { } // klucz serwera zostaje w pamięci; zapisze go następna zmiana bazy
        });
        // Pytania przychodzą z wątku łączenia: okno w wątku UI, wątek łączenia czeka na odpowiedź.
        Remote.ConfirmHostKey = q => OnUi(() => ServerDialogs.TrustHostKeyAsync(q));
        Remote.ConfirmCertificate = q => OnUi(() => ServerDialogs.TrustCertificateAsync(q));
        Remote.AskSecret = q => OnUi(() => ServerDialogs.AskSecretAsync(q));
    }

    static T OnUi<T>(Func<Task<T>> ask) => Dispatcher.UIThread.InvokeAsync(ask).GetAwaiter().GetResult();
}
