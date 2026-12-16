using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Models;
using Microsoft.Win32;

namespace Explorer3000.Dialogs;

public partial class WorkspaceDialog : Wpf.Ui.Controls.FluentWindow
{
    readonly List<TextBox> _boxes = new();
    readonly List<string> _initialHomes;

    public string WorkspaceName => NameBox.Text.Trim();
    public string TemplateId => (TemplateBox.SelectedItem as LayoutTemplate ?? LayoutTemplates.Get(null)).Id;
    public List<string> Homes => _boxes.Select(b => b.Text.Trim()).ToList();

    public WorkspaceDialog(string title, string name, string templateId, IEnumerable<string> homes)
    {
        InitializeComponent();
        Title = title;
        Bar.Title = title;
        NameBox.Text = name;
        _initialHomes = homes.ToList();

        TemplateBox.ItemsSource = LayoutTemplates.All;
        TemplateBox.SelectedItem = LayoutTemplates.Get(templateId);

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    void TemplateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TemplateBox.SelectedItem is not LayoutTemplate t) return;
        var current = _boxes.Count > 0 ? Homes : _initialHomes;
        RebuildRows(t, current);
    }

    void RebuildRows(LayoutTemplate t, List<string> current)
    {
        PanesHost.Children.Clear();
        _boxes.Clear();
        int n = 0;
        for (int c = 0; c < t.RowsPerColumn.Length; c++)
        {
            int rows = t.RowsPerColumn[c];
            for (int r = 0; r < rows; r++)
            {
                string label = rows <= 1 ? L.T($"Panel {n + 1}: kolumna {c + 1}")
                    : r == 0 ? L.T($"Panel {n + 1}: kolumna {c + 1}, góra")
                    : L.T($"Panel {n + 1}: kolumna {c + 1}, dół");
                string path = n < current.Count && !string.IsNullOrWhiteSpace(current[n]) ? current[n] : KnownPaths.DefaultFor(n);

                var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                var box = new TextBox { Text = path };
                var pick = new Button { Content = L.T("Wybierz…"), Margin = new Thickness(6, 0, 0, 0) };
                pick.Click += (_, _) => Pick(box);

                Grid.SetColumn(box, 1);
                Grid.SetColumn(pick, 2);
                grid.Children.Add(text);
                grid.Children.Add(box);
                grid.Children.Add(pick);
                PanesHost.Children.Add(grid);
                _boxes.Add(box);
                n++;
            }
        }
    }

    void Pick(TextBox box)
    {
        var dlg = new OpenFolderDialog { Title = L.T("Wybierz folder domowy panelu") };
        if (Directory.Exists(box.Text)) dlg.InitialDirectory = box.Text;
        if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (WorkspaceName.Length == 0)
        {
            MessageBox.Show(this, L.T("Podaj nazwę obszaru."), L.T("Obszar roboczy"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var missing = Homes.FirstOrDefault(h => !Directory.Exists(h));
        if (missing != null)
        {
            MessageBox.Show(this, L.T($"Folder nie istnieje:\n{missing}"), L.T("Obszar roboczy"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
