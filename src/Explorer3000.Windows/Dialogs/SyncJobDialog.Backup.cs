using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using PasswordBox = System.Windows.Controls.PasswordBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Rodzaj zadania (E7 na Windows): synchronizacja folderów albo repozytorium restic - z polami kopii zamiast par
/// folderów. Migawki btrfs i maszyny libvirt są tylko na Linuksie (zadania z Linuksa zachowują ustawienia).
/// </summary>
public sealed partial class SyncJobDialog
{
    readonly ComboBox _kind = Steady.Choice(new() { MinWidth = 300, Margin = new Thickness(8, 0, 0, 0) });
    IReadOnlyList<SyncJobKind> _kinds = SyncBackups.Kinds();
    readonly StackPanel _backupPart = new();
    /// <summary>Pary folderów albo pola kopii: zawsze to samo miejsce, więc zmiana rodzaju nic pod spodem nie przesuwa.</summary>
    Variants? _kindParts;
    FrameworkElement? _folderPart;
    /// <summary>Rodzaj z Linuksa (migawki btrfs, maszyna) na Windows: zamiast pól jest wyjaśnienie.</summary>
    readonly TextBlock _linuxOnly = Label(L.T("Ten rodzaj zadania działa tylko na Linuksie. Jego ustawienia zostają bez zmian."), secondary: true, size: 13);
    readonly TextBlock _bHelp = Steady.Lines(Label("", secondary: true, size: 12), 4);
    /// <summary>Gdy brakuje restic: w miejscu opisu kopii, z poleceniem instalacji.</summary>
    readonly Notice _missing = new(3);
    Variants? _bIntro;
    readonly TextBox _bSources = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 120, FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBox _bTarget = new();
    readonly PasswordBox _bPassword = new();
    readonly CheckBox _bCheck = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBox _bDaily = new() { Width = 50 }, _bWeekly = new() { Width = 50 }, _bMonthly = new() { Width = 50 };
    SyncBackupSettings? _keptBackup;

    SyncJobKind SelectedKind => _kinds[Math.Max(0, _kind.SelectedIndex)];
    bool IsBackupKind => SelectedKind != SyncJobKind.Folders;

    void AddKindSelector(StackPanel body, SyncJob src)
    {
        // Zadanie z Linuksa (btrfs, libvirt) na Windows: rodzaj widoczny, ustawienia zachowane, uruchomienie zgłosi błąd.
        if (!_kinds.Contains(src.Kind)) _kinds = _kinds.Append(src.Kind).ToList();
        _keptBackup = src.Backup;
        _kind.ItemsSource = _kinds.Select(k => (SyncBackups.KindGlyph(k) + " " + SyncBackups.KindName(k)).Trim()).ToList();
        _kind.SelectedIndex = Math.Max(0, _kinds.ToList().IndexOf(src.Kind));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var label = Label(L.T("Zadanie:"), size: 14);
        label.FontWeight = FontWeights.SemiBold;
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        row.Children.Add(_kind);
        row.Visibility = _kinds.Count > 1 ? Visibility.Visible : Visibility.Collapsed; // układ: raz, przy budowaniu okna
        body.Children.Add(row);

        var b = src.Backup ?? new SyncBackupSettings();
        _bSources.Text = string.Join(Environment.NewLine, b.Sources);
        _bTarget.Text = b.Target;
        _bCheck.IsChecked = b.Check;
        _bCheck.Content = L.T("Po kopii sprawdź, czy da się ją odczytać"); // układ: raz, przy budowaniu okna
        _bDaily.Text = b.KeepDaily.ToString();
        _bWeekly.Text = b.KeepWeekly.ToString();
        _bMonthly.Text = b.KeepMonthly.ToString();

        _bHelp.Text = L.T("Kopia jest zaszyfrowana, a kolejne zapisują tylko to, co się zmieniło. Hasło jest w magazynie haseł systemu. Przywracanie: menu zadania → „Przywróć z kopii…”.")
            + " " + L.T("Pliki otwarte w innych programach skopiują się pewnie tylko po uruchomieniu Explorera jako administrator.");
        _bIntro = new Variants(_bHelp, _missing) { Height = 84 };
        _backupPart.Children.Add(Header(L.T("Kopia")));
        _backupPart.Children.Add(_bIntro);
        // Najpierw to, co wspólne, potem lista folderów, jak w Linuksie.
        var browse = new Button { Content = L.T("Wybierz…"), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Wybierz folder") };
        browse.Click += (_, _) =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder kopii"), _bTarget.Text, allowRemote: false) is { } p) _bTarget.Text = p;
        };
        var targetBox = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        targetBox.Children.Add(browse);
        targetBox.Children.Add(_bTarget);
        _bTarget.ToolTip = L.T("folder, sftp:jan@serwer:/kopie, rclone:remote:kopie, s3:…");
        _backupPart.Children.Add(Row(L.T("Gdzie zapisać kopię:"), targetBox));
        var keep = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var c in new FrameworkElement[] { Label(L.T("Zostaw kopii:"), size: 13), _bDaily, Label(L.T("dziennych"), secondary: true, size: 13),
                     _bWeekly, Label(L.T("tygodniowych"), secondary: true, size: 13), _bMonthly, Label(L.T("miesięcznych"), secondary: true, size: 13) })
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            c.Margin = new Thickness(0, 0, 8, 0);
            keep.Children.Add(c);
        }
        _backupPart.Children.Add(keep);
        _backupPart.Children.Add(Row(L.T("Hasło kopii:"), _bPassword));
        // Pole hasła w Windows nie ma podpowiedzi w środku, więc rada stoi pod nim.
        var advice = Steady.Line(Label(SyncBackups.Secrets?.Exists(ResticBackup.PasswordTarget(src)) == true
            ? L.T("zapisane - wpisz, aby zmienić") : L.T("wymyśl hasło i zapisz je też poza komputerem - bez niego kopii nie odczytasz"), secondary: true, size: 12));
        _backupPart.Children.Add(Row("", advice));
        _backupPart.Children.Add(_bCheck);
        var list = Label(L.T("Foldery do kopii (jeden w wierszu, pełne ścieżki):"), size: 13);
        list.Margin = new Thickness(0, 10, 0, 4);
        _backupPart.Children.Add(list);
        _backupPart.Children.Add(_bSources);
        _kind.SelectionChanged += (_, _) =>
        {
            Status.Clear();
            UpdateKind();
        };
    }

    static Grid Row(string label, FrameworkElement box)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Label(label, size: 13);
        l.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(l);
        Grid.SetColumn(box, 1);
        g.Children.Add(box);
        return g;
    }

    void AddKindParts(StackPanel body, FrameworkElement folderPart)
    {
        _folderPart = folderPart;
        _backupPart.VerticalAlignment = _linuxOnly.VerticalAlignment = VerticalAlignment.Top;
        _linuxOnly.Margin = new Thickness(0, 14, 0, 0); // układ: raz, przy budowaniu okna
        _kindParts = new Variants(folderPart, _backupPart, _linuxOnly);
        body.Children.Add(_kindParts);
    }

    /// <summary>Brak restic widać od razu, a nie dopiero po uruchomieniu zadania.</summary>
    void CheckPrograms()
    {
        bool missing = SelectedKind == SyncJobKind.Restic && ResticRestoreDialog.ResticMissing(_missing, CheckPrograms);
        _bIntro?.Show(missing ? _missing : _bHelp);
    }

    void UpdateKind()
    {
        if (_kindParts == null) return;
        CheckPrograms();
        _kindParts.Show(SelectedKind switch
        {
            SyncJobKind.Folders => _folderPart,
            SyncJobKind.Restic => _backupPart,
            _ => _linuxOnly,
        });
    }

    /// <summary>Pole, którego dotyczy błąd ustawień kopii.</summary>
    FrameworkElement BackupField(SyncJob job) => job.Backup is { Target.Length: 0 } ? _bTarget : _bSources;

    (SyncBackupSettings? Settings, string? Error) ReadBackup()
    {
        if (!IsBackupKind) return (null, null);
        if (SelectedKind != SyncJobKind.Restic) return (_keptBackup, null); // rodzaj z Linuksa: bez zmian
        if (!int.TryParse(_bDaily.Text.Trim(), out var d) || !int.TryParse(_bWeekly.Text.Trim(), out var w) || !int.TryParse(_bMonthly.Text.Trim(), out var m) || d < 0 || w < 0 || m < 0)
            return (null, L.T("Retencja: liczby kopii dziennych, tygodniowych i miesięcznych (0 lub więcej)."));
        return (new SyncBackupSettings
        {
            Sources = _bSources.Text.Split('\n').Select(x => x.Trim().Trim('"')).Where(x => x.Length > 0).ToList(),
            Target = _bTarget.Text.Trim().Trim('"'),
            Check = _bCheck.IsChecked == true,
            KeepDaily = d,
            KeepWeekly = w,
            KeepMonthly = m,
        }, null);
    }

    string? SaveBackupSecret(SyncJob job)
    {
        if (job.Kind != SyncJobKind.Restic) return null;
        var pass = _bPassword.Password;
        if (pass.Length == 0)
            return SyncBackups.Secrets?.Exists(ResticBackup.PasswordTarget(job)) == true ? null : L.T("Podaj hasło kopii.");
        if (SyncBackups.Secrets == null) return L.T("Nie ma gdzie zapisać hasła: nie działa Menedżer poświadczeń Windows. Uruchom program jeszcze raz i zapisz ponownie.");
        try
        {
            SyncBackups.Secrets.Set(ResticBackup.PasswordTarget(job), "restic", pass);
            return null;
        }
        catch (Exception ex) { return L.T("Nie udało się zapisać hasła: ") + SystemMessages.Explain(ex.Message); }
    }
}
