using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Ustawienia synchronizacji (⚙ w panelu): dwa domyślne katalogi kopii. „Dodaj do synchronizacji” na folderze
/// proponuje pierwszy z nich (jako podfolder o nazwie folderu), a kreator ma przyciski do obu.
/// </summary>
public sealed class SyncSettingsDialog : DialogBase
{
    public List<string> Targets { get; private set; } = new();

    readonly TextBox[] _boxes;
    readonly TextBlock _error;

    public SyncSettingsDialog(IReadOnlyList<string> targets) : base(L.T("Ustawienia synchronizacji"), 620)
    {
        SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        var title = Label(L.T("Domyślne katalogi kopii"));
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(0, 6, 0, 4);
        body.Children.Add(title);
        var help = Label(L.T("Prawy klik na folderze → „Dodaj do synchronizacji” proponuje kopię do pierwszego katalogu, np. D:\\BACKUP\\Dokumenty. W kreatorze zadania oba są pod ręką jako przyciski „Kopia do:”."), secondary: true, size: 13);
        help.TextWrapping = TextWrapping.Wrap;
        help.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(help);

        _boxes = new TextBox[2];
        for (int i = 0; i < 2; i++)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = Label(i == 0 ? L.T("Pierwszy") : L.T("Drugi"), size: 13);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            var box = new TextBox { Text = i < targets.Count ? targets[i] : "" };
            var browse = new Button { Content = "…", Margin = new Thickness(4, 0, 0, 0), ToolTip = L.T("Wybierz folder") };
            browse.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Domyślny katalog kopii") };
                if (Directory.Exists(box.Text)) dlg.InitialDirectory = box.Text;
                if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
            };
            Grid.SetColumn(box, 1);
            Grid.SetColumn(browse, 2);
            grid.Children.Add(lbl);
            grid.Children.Add(box);
            grid.Children.Add(browse);
            body.Children.Add(grid);
            _boxes[i] = box;
        }

        _error = Label("", size: 13);
        _error.Foreground = Brushes.IndianRed;
        body.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = L.T("Zapisz"), MinWidth = 100, IsDefault = true };
        save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        save.Foreground = Brushes.White;
        save.Click += (_, _) => Save();
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        SetBody(body);
    }

    void Save()
    {
        var list = _boxes.Select(b => b.Text.Trim().Trim('"')).Where(t => t.Length > 0).ToList();
        if (list.FirstOrDefault(t => !Path.IsPathFullyQualified(t)) is { } bad)
        {
            _error.Text = L.T("Podaj pełną ścieżkę: ") + bad;
            return;
        }
        Targets = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        DialogResult = true;
    }
}
