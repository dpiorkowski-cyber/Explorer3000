using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Edytor zadania: rodzaj zadania (E5-E7) - foldery albo kopia (migawki btrfs, maszyna libvirt, restic) - z polami
/// kopii zamiast par folderów, oraz opcja „źródło z migawki btrfs” dla zadań folderowych.
/// </summary>
public sealed partial class SyncJobWindow
{
    readonly ComboBox _kind = Steady.Choice(new() { MinWidth = 300 });
    readonly IReadOnlyList<SyncJobKind> _kinds = SyncBackups.Kinds();
    readonly StackPanel _backupPart = new() { Spacing = 6 };
    /// <summary>Pary folderów albo pola kopii: zawsze to samo miejsce, więc zmiana rodzaju nic pod spodem nie przesuwa.</summary>
    Variants? _kindParts;
    Control? _folderPart;
    readonly TextBox _bSource = new();
    readonly TextBox _bSources = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 120, FontFamily = new FontFamily("monospace") };
    readonly TextBox _bTarget = new();
    readonly TextBox _bConnection = new();
    readonly TextBox _bPassword = new() { PasswordChar = '•' };
    readonly CheckBox _bCheck = new();
    readonly TextBox _bDaily = new() { Width = 50 }, _bWeekly = new() { Width = 50 }, _bMonthly = new() { Width = 50 };
    readonly TextBlock _bHelp = Steady.Lines(Look.Text("", 12, muted: true), 4);
    readonly CheckBox _snapshotSource = new();
    readonly MissingProgramsPanel _missing = new();
    /// <summary>Opis rodzaju kopii albo, w tym samym miejscu, brakujący program z przyciskiem instalacji.</summary>
    Variants? _bIntro;
    Variants? _bFields;
    /// <summary>Pod „Zostaw kopii”: hasło (restic, aplikacja) albo, w tym samym miejscu, to, co kopiować (migawki, maszyna).</summary>
    Variants? _bSecond;
    Control? _secret, _sourceRow;
    Control? _fMachine, _fRestic;
    Control? _rowPassword;
    Slot? _rowCheck, _libvirtPart, _btrfsPart, _connectionPlace;
    TextBlock? _sourceLabel, _targetLabel;
    readonly WrapPanel _domains = new() { Orientation = Orientation.Horizontal };
    readonly ListMessage _domainsNote = new();
    readonly TextBlock _snapshotWhy = Steady.Lines(Look.Text("", 12, muted: true), 2);
    Button? _snapshotCopy;

    SyncJobKind SelectedKind => _kinds[Math.Max(0, _kind.SelectedIndex)];
    bool IsBackupKind => SelectedKind != SyncJobKind.Folders;

    /// <summary>Lista rodzajów zaraz pod nazwą (gdy system ma tylko foldery - ukryta).</summary>
    void AddKindSelector(SyncJob src)
    {
        _kind.ItemsSource = _kinds.Select(k => (SyncBackups.KindGlyph(k) + " " + SyncBackups.KindName(k)).Trim()).ToList();
        _kind.SelectedIndex = Math.Max(0, _kinds.ToList().IndexOf(src.Kind));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var label = Look.Text(L.T("Zadanie:"), 14, bold: true);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        row.Children.Add(_kind);
        row.IsVisible = _kinds.Count > 1; // układ: raz, przy budowaniu okna
        Body.Children.Add(row);

        var b = src.Backup ?? new SyncBackupSettings();
        _bSource.Text = b.Source;
        _bSources.Text = string.Join("\n", b.Sources);
        _bTarget.Text = b.Target;
        _bConnection.Text = b.Connection;
        _bCheck.IsChecked = b.Check;
        _bCheck.Content = L.T("Po kopii sprawdź, czy da się ją odczytać");
        _bDaily.Text = b.KeepDaily.ToString();
        _bWeekly.Text = b.KeepWeekly.ToString();
        _bMonthly.Text = b.KeepMonthly.ToString();
        _bPassword.PlaceholderText = SyncBackups.Secrets?.Exists(ResticBackup.PasswordTarget(src)) == true
            ? L.T("zapisane - wpisz, aby zmienić") : L.T("wymyśl hasło i zapisz je też poza komputerem - bez niego kopii nie odczytasz");

        _sourceLabel = Steady.Room(Look.Text("", 13), L.T("Maszyna wirtualna:"), L.T("Podwolumen (snapper):"));
        _targetLabel = Steady.Room(Look.Text("", 13), L.T("Gdzie zapisać kopię:"), L.T("Folder kopii:"));
        _bConnection.PlaceholderText = L.F("puste = {0}", SyncBackupSettings.DefaultLibvirtConnection);
        var rowConnection = Labeled(Look.Text(L.T("Połączenie:"), 13), _bConnection);
        _rowPassword = Labeled(Look.Text(L.T("Hasło kopii:"), 13), _bPassword);
        _rowCheck = new Slot(_bCheck, shown: true);
        var browse = Look.Button(L.T("Wybierz…"), async () =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder kopii"), _bTarget.Text) is { } p) _bTarget.Text = p;
        }, L.T("Wybierz folder"));
        browse.Margin = new Thickness(6, 0, 0, 0);
        var targetRow = Labeled(_targetLabel, _bTarget, browse);
        var keep = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var c in new Control[] { Look.Text(L.T("Zostaw kopii:"), 13), _bDaily, Look.Text(L.T("dziennych"), 13, muted: true),
                     _bWeekly, Look.Text(L.T("tygodniowych"), 13, muted: true), _bMonthly, Look.Text(L.T("miesięcznych"), 13, muted: true) })
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            keep.Children.Add(c);
        }
        // Lista maszyn: stała wysokość, także w trakcie szukania i gdy nic nie ma.
        var domains = new Panel { Children = { new ScrollViewer { Content = _domains, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, _domainsNote } };
        var connection = new Slot(rowConnection, shown: true);
        _connectionPlace = connection;
        _libvirtPart = new Slot(Look.Framed(domains, new Thickness(8)), shown: true);
        domains.Height = 150;
        var btrfs = new StackPanel { Spacing = 6 };
        AddRootHelperHint(btrfs);
        _btrfsPart = new Slot(btrfs);
        _fMachine = new Panel { VerticalAlignment = VerticalAlignment.Top, Children = { _libvirtPart, _btrfsPart } };
        _sourceRow = new StackPanel { Spacing = 6, Children = { Labeled(_sourceLabel, _bSource), connection } };
        _sourceRow.VerticalAlignment = VerticalAlignment.Top;
        _secret = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top, Children = { _rowPassword, _rowCheck } };
        _bSecond = new Variants(_secret, _sourceRow);
        _fRestic = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { Look.Text(L.T("Foldery do kopii (jeden w wierszu, pełne ścieżki):"), 13), _bSources },
        };
        _appPart.VerticalAlignment = VerticalAlignment.Top;
        AddAppFields(src);
        _bIntro = new Variants(_bHelp, _missing) { Height = 84 };
        _bFields = new Variants(_fMachine, _fRestic, _appPart);
        _backupPart.VerticalAlignment = VerticalAlignment.Top;
        _backupPart.Children.Add(Header(L.T("Kopia")));
        // Najpierw to, co wspólne dla wszystkich kopii, potem pola rodzaju: krótsze zostawiają miejsce na końcu, nie w środku.
        foreach (var c in new Control[] { _bIntro, targetRow, keep, _bSecond, _bFields }) _backupPart.Children.Add(c);
        _kind.SelectionChanged += (_, _) =>
        {
            Status.Clear();
            UpdateKind();
        };
        // Lista maszyn należy do połączenia: po wpisaniu innego wczytuje się od nowa.
        _bConnection.LostFocus += (_, _) =>
        {
            if (SelectedKind == SyncJobKind.Libvirt && Connection != _domainsOf) _ = LoadDomainsAsync();
        };
    }

    void AddKindParts(Control folder)
    {
        _folderPart = folder;
        _kindParts = new Variants(folder, _backupPart);
        Body.Children.Add(_kindParts);
    }

    /// <summary>Migawki wymagają pomocnika roota: co to jest i polecenie do skopiowania.</summary>
    void AddRootHelperHint(StackPanel panel)
    {
        var hint = Look.Text(RootHelper.InstallHint, 12, muted: true);
        hint.TextWrapping = TextWrapping.Wrap;
        var copy = Look.Button(L.T("Kopiuj polecenie"), () => _ = Pieces.CopyAsync(this,
            $"sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user {Environment.UserName} --source / --target <folder>"),
            L.T("Kopiuje polecenie z Twoim loginem. Przed uruchomieniem zamień <folder> na folder na dysku kopii."));
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(hint);
        panel.Children.Add(copy);
    }

    string? _domainsOf;
    string Connection => (_bConnection.Text ?? "").Trim() is { Length: > 0 } c ? c : SyncBackupSettings.DefaultLibvirtConnection;

    static DockPanel Labeled(TextBlock label, Control box, Control? right = null)
    {
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 8, 0);
        label.MinWidth = 150;
        var row = new DockPanel();
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        if (right != null)
        {
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
        }
        row.Children.Add(box);
        return row;
    }

    /// <summary>„Źródło z migawki btrfs” w opcjach zadania folderowego (Linux).</summary>
    void AddSnapshotOption(StackPanel options, SyncJob src)
    {
        options.Children.Add(Header(L.T("Spójne źródło")));
        _snapshotSource.IsChecked = src.SnapshotSource;
        _snapshotSource.Content = L.T("Czytaj źródło z migawki btrfs (pomocnik roota)"); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_snapshotSource, L.T("Przed analizą powstaje migawka tylko do odczytu podwolumenu z folderem źródłowym; kopia odpowiada stanowi z jednej chwili (także otwarte bazy, pliki zmieniane w trakcie). Po przebiegu migawka jest usuwana. Tylko lustro i aktualizacja."));
        options.Children.Add(_snapshotSource);
        options.Children.Add(_snapshotWhy);
        if (BtrfsSourceSnapshot.ConfiguredSources().Count == 0) AddRootHelperHint(options);
        _snapshotSource.IsCheckedChanged += (_, _) => UpdateSnapshotOption();
    }

    /// <summary>Migawka źródła: bez pomocnika roota albo przy synchronizacji w obie strony nie da się jej włączyć.</summary>
    void UpdateSnapshotOption()
    {
        if (_modes == null) return;
        string why = BtrfsSourceSnapshot.ConfiguredSources().Count == 0 ? L.T("Niedostępne: najpierw zainstaluj pomocnika roota (polecenie niżej).")
            : Mode is SyncMode.TwoWay or SyncMode.Merge ? L.T("Niedostępne przy synchronizacji w obie strony i scalaniu: działa tylko w lustrze i aktualizacji.")
            : "";
        // Zaznaczoną da się zawsze odznaczyć.
        Pieces.Enable(_snapshotSource, why.Length == 0 || _snapshotSource.IsChecked == true, why);
        _snapshotWhy.Text = why;
    }

    /// <summary>Programy potrzebne wybranej kopii: brak widać od razu, a nie dopiero po uruchomieniu.</summary>
    void CheckPrograms()
    {
        _missing.Show(SyncBackups.Programs(SelectedKind, localApp: AppHostText.Length == 0));
        _bIntro?.Show(_missing.IsVisible ? _missing : _bHelp);
    }

    void UpdateKind()
    {
        if (_kindParts == null) return;
        CheckPrograms();
        var kind = SelectedKind;
        bool backup = kind != SyncJobKind.Folders;
        _kindParts.Show(backup ? _backupPart : _folderPart);
        if (!backup) return;
        _bFields!.Show(kind switch
        {
            SyncJobKind.Restic => _fRestic,
            SyncJobKind.AppBackup => _appPart,
            _ => _fMachine,
        });
        _bSecond!.Show(kind is SyncJobKind.Restic or SyncJobKind.AppBackup ? _secret : _sourceRow);
        _rowCheck!.Shown = kind == SyncJobKind.Restic;
        _libvirtPart!.Shown = _connectionPlace!.Shown = kind == SyncJobKind.Libvirt;
        _btrfsPart!.Shown = kind == SyncJobKind.BtrfsSend;
        // Kopia aplikacji: 14 dziennych i 12 miesięcznych zamiast domyślnych dla folderów (zmienione pola zostają).
        var unchanged = new SyncBackupSettings();
        if (kind == SyncJobKind.AppBackup && Result.Backup == null && _bDaily.Text == unchanged.KeepDaily.ToString() && _bWeekly.Text == unchanged.KeepWeekly.ToString())
            (_bDaily.Text, _bWeekly.Text, _bMonthly.Text) = ("14", "0", "12");
        _sourceLabel!.Text = kind == SyncJobKind.Libvirt ? L.T("Maszyna wirtualna:") : L.T("Podwolumen (snapper):");
        _targetLabel!.Text = kind is SyncJobKind.Restic or SyncJobKind.AppBackup ? L.T("Gdzie zapisać kopię:") : L.T("Folder kopii:");
        _bTarget.PlaceholderText = kind is SyncJobKind.Restic or SyncJobKind.AppBackup ? L.T("folder, sftp:jan@serwer:/kopie, rclone:remote:kopie, s3:…") : L.T("folder na dysku kopii");
        if (kind == SyncJobKind.BtrfsSend && string.IsNullOrWhiteSpace(_bSource.Text)) _bSource.Text = "/";
        else if (kind == SyncJobKind.Libvirt && _bSource.Text == "/") _bSource.Text = ""; // podpowiedziany podwolumen to nie nazwa maszyny
        _bHelp.Text = kind switch
        {
            SyncJobKind.BtrfsSend => L.T("Najnowsza migawka snappera trafia do folderu kopii, przyrostowo od poprzedniej. Folder kopii musi być na dysku btrfs i być wpisany jako cel pomocnika roota."),
            SyncJobKind.Libvirt => L.T("Kopiowana jest tylko wyłączona maszyna: definicja XML, dyski plikowe (z zachowaniem dziur) i NVRAM, do <folder>/<maszyna>/<data>. Do wyłączenia i włączenia maszyny służą polecenia przed / po (np. virsh shutdown --mode acpi)."),
            SyncJobKind.Restic => L.T("Kopia jest zaszyfrowana, a kolejne zapisują tylko to, co się zmieniło. Hasło jest w magazynie haseł systemu. Przywracanie: menu zadania → „Przywróć z kopii…”."),
            SyncJobKind.AppBackup => L.T("Bazy, pliki i konfiguracja trafiają do jednej zaszyfrowanej kopii (restic), a aplikacja działa w tym czasie dalej. Najlepiej zapisuj ją na innym dysku niż ten z aplikacją. Gdy danych nagle ubędzie, stare kopie nie są usuwane. Pierwszą kopię uruchom ręcznie. Przywracanie: menu zadania → „Przywróć aplikację…”."),
            _ => "",
        };
        if (kind == SyncJobKind.Libvirt && _domains.Children.Count == 0) _ = LoadDomainsAsync();
    }

    async Task LoadDomainsAsync()
    {
        var conn = _domainsOf = Connection;
        _domains.Children.Clear(); // układ: w ramce o stałej wysokości
        _domainsNote.Show(L.T("Szukam maszyn wirtualnych…"));
        var list = await Task.Run(() => LibvirtBackup.Domains(conn));
        if (conn != _domainsOf) return; // w tym czasie wpisano inne połączenie
        ShowDomains(list);
    }

    void ShowDomains(IReadOnlyList<string> list)
    {
        _domains.Children.Clear(); // układ: w ramce o stałej wysokości
        foreach (var d in list)
        {
            var btn = Look.Button(d, () => _bSource.Text = d);
            btn.Margin = new Thickness(0, 0, 6, 4);
            _domains.Children.Add(btn);
        }
        if (list.Count > 0) _domainsNote.Hide();
        else _domainsNote.Show(L.T("Nie widać żadnej maszyny wirtualnej"), L.T("Sprawdź połączenie wyżej albo wpisz nazwę maszyny samodzielnie."),
            Look.Button(L.T("Spróbuj ponownie"), () => _ = LoadDomainsAsync()));
    }

    /// <summary>Ustawienia kopii z pól (null przy zadaniu folderowym) albo błąd.</summary>
    (SyncBackupSettings? Settings, string? Error) ReadBackup()
    {
        if (!IsBackupKind) return (null, null);
        static string Path(string? t) => (t ?? "").Trim().Trim('"', '\'') is var s && s.StartsWith('~') ? KnownPaths.Profile + s[1..] : (t ?? "").Trim().Trim('"', '\'');
        if (!int.TryParse(_bDaily.Text?.Trim(), out var d) || !int.TryParse(_bWeekly.Text?.Trim(), out var w) || !int.TryParse(_bMonthly.Text?.Trim(), out var m) || d < 0 || w < 0 || m < 0)
            return (null, L.T("Retencja: liczby kopii dziennych, tygodniowych i miesięcznych (0 lub więcej)."));
        bool repository = SelectedKind is SyncJobKind.Restic or SyncJobKind.AppBackup;
        var target = repository ? (_bTarget.Text ?? "").Trim() : Path(_bTarget.Text);
        if (repository && target.StartsWith('~')) target = KnownPaths.Profile + target[1..];
        var b = new SyncBackupSettings
        {
            Source = SelectedKind == SyncJobKind.BtrfsSend ? Path(_bSource.Text) : (_bSource.Text ?? "").Trim(),
            Sources = (_bSources.Text ?? "").Split('\n').Select(Path).Where(x => x.Length > 0).ToList(),
            Target = target,
            Connection = (_bConnection.Text ?? "").Trim() is { Length: > 0 } c ? c : SyncBackupSettings.DefaultLibvirtConnection,
            Check = _bCheck.IsChecked == true,
            KeepDaily = d,
            KeepWeekly = w,
            KeepMonthly = m,
            App = SelectedKind == SyncJobKind.AppBackup ? ReadApp() : null,
        };
        return (b, null);
    }

    /// <summary>Po zapisie zadania restic: nowe hasło do magazynu haseł systemu (puste pole = bez zmian).</summary>
    string? SaveBackupSecret(SyncJob job)
    {
        if (job.Kind is not (SyncJobKind.Restic or SyncJobKind.AppBackup)) return null;
        var pass = _bPassword.Text ?? "";
        if (pass.Length == 0)
            return SyncBackups.Secrets?.Exists(ResticBackup.PasswordTarget(job)) == true ? null : L.T("Podaj hasło kopii.");
        if (SyncBackups.Secrets == null) return L.T("Nie ma gdzie zapisać hasła: w systemie nie działa magazyn haseł (np. KWallet albo GNOME Keyring). Uruchom go i zapisz jeszcze raz.");
        try
        {
            SyncBackups.Secrets.Set(ResticBackup.PasswordTarget(job), "restic", pass);
            return null;
        }
        catch (Exception ex) { return L.T("Nie udało się zapisać hasła: ") + SystemMessages.Explain(ex.Message); }
    }

    /// <summary>Pole, którego dotyczy błąd ustawień kopii.</summary>
    Control BackupField(SyncJob job)
    {
        if (job.Kind == SyncJobKind.AppBackup && job.Backup?.App is { } app && app.Host.Length > 0 && app.KeyFile.Length == 0) return _aInstall!;
        if (job.Backup is { Target.Length: 0 }) return _bTarget;
        return job.Kind switch
        {
            SyncJobKind.Restic => _bSources,
            SyncJobKind.AppBackup => _aProjects,
            _ => _bSource,
        };
    }
}
