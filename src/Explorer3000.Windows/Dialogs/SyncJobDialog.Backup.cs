using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using PasswordBox = System.Windows.Controls.PasswordBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Rodzaj zadania (E7 na Windows): synchronizacja folderów albo repozytorium restic - z polami kopii zamiast par
/// folderów. Migawki btrfs i maszyny libvirt są tylko na Linuksie (zadania z Linuksa zachowują ustawienia).
/// </summary>
public sealed partial class SyncJobDialog
{
    readonly ComboBox _kind = new() { MinWidth = 280, Margin = new Thickness(8, 0, 0, 0) };
    IReadOnlyList<SyncJobKind> _kinds = SyncBackups.Kinds();
    readonly StackPanel _backupPart = new();
    readonly List<UIElement> _folderControls = new();
    readonly TextBox _bSources = new() { AcceptsReturn = true, MinHeight = 56, MaxHeight = 130, FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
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
        row.Visibility = _kinds.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        body.Children.Add(row);

        var b = src.Backup ?? new SyncBackupSettings();
        _bSources.Text = string.Join(Environment.NewLine, b.Sources);
        _bTarget.Text = b.Target;
        _bCheck.IsChecked = b.Check;
        _bCheck.Content = L.T("Po kopii sprawdź, czy da się ją odczytać");
        _bDaily.Text = b.KeepDaily.ToString();
        _bWeekly.Text = b.KeepWeekly.ToString();
        _bMonthly.Text = b.KeepMonthly.ToString();

        _backupPart.Children.Add(Header(L.T("Kopia")));
        if (BackupFolder.MissingRestic(text =>
            {
                var missing = Label(text, size: 13);
                missing.TextWrapping = TextWrapping.Wrap;
                missing.Foreground = Look.Error;
                return missing;
            }) is { } restic) _backupPart.Children.Add(restic);
        _backupPart.Children.Add(Label(L.T("Foldery do kopii (jeden w wierszu, pełne ścieżki):"), size: 13));
        _backupPart.Children.Add(_bSources);
        _backupPart.Children.Add(Row(L.T("Gdzie zapisać kopię:"), _bTarget));
        _bTarget.ToolTip = L.T("folder, sftp:ja@serwer:/kopie, rclone:remote:kopie, s3:…");
        _backupPart.Children.Add(Row(L.T("Hasło kopii:"), _bPassword));
        _bPassword.ToolTip = SyncBackups.Secrets?.Exists(ResticBackup.PasswordTarget(src)) == true
            ? L.T("zapisane - wpisz, aby zmienić") : L.T("wymyśl hasło i zapisz je też poza komputerem - bez niego kopii nie odczytasz");
        _backupPart.Children.Add(_bCheck);
        var keep = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var c in new FrameworkElement[] { Label(L.T("Zostaw kopii:"), size: 13), _bDaily, Label(L.T("dziennych"), secondary: true, size: 13),
                     _bWeekly, Label(L.T("tygodniowych"), secondary: true, size: 13), _bMonthly, Label(L.T("miesięcznych"), secondary: true, size: 13) })
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            c.Margin = new Thickness(0, 0, 8, 0);
            keep.Children.Add(c);
        }
        _backupPart.Children.Add(keep);
        var help = Label(L.T("Kopia jest zaszyfrowana, a kolejne zapisują tylko to, co się zmieniło. Hasło jest w magazynie haseł systemu. Przywracanie: menu zadania → „Przywróć z restic…”.")
            + " " + L.T("Pliki otwarte w innych programach skopiują się pewnie tylko po uruchomieniu Explorera jako administrator."), secondary: true, size: 12);
        help.TextWrapping = TextWrapping.Wrap;
        help.Margin = new Thickness(0, 6, 0, 0);
        _backupPart.Children.Add(help);
        body.Children.Add(_backupPart);
        _kind.SelectionChanged += (_, _) => UpdateKind();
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

    void MarkFolderControls(StackPanel body, int from)
    {
        for (int i = from; i < body.Children.Count; i++) _folderControls.Add(body.Children[i]);
    }

    void UpdateKind()
    {
        bool backup = IsBackupKind;
        foreach (var c in _folderControls) c.Visibility = backup ? Visibility.Collapsed : Visibility.Visible;
        _backupPart.Visibility = backup && SelectedKind == SyncJobKind.Restic ? Visibility.Visible : Visibility.Collapsed;
    }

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
        if (SyncBackups.Secrets == null) return L.T("Brak magazynu haseł systemu (Menedżer poświadczeń).");
        try
        {
            SyncBackups.Secrets.Set(ResticBackup.PasswordTarget(job), "restic", pass);
            return null;
        }
        catch (Exception ex) { return L.T("Nie udało się zapisać hasła: ") + ex.Message; }
    }
}
