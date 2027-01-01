using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Nowy albo edytowany obszar roboczy: nazwa, układ paneli i foldery domowe paneli.</summary>
public sealed class WorkspaceDialog : DialogBase
{
    readonly List<TextBox> _boxes = new();
    readonly List<string> _initialHomes;
    readonly TextBox _name = new() { Margin = new Thickness(0, 4, 0, 14) };
    readonly ComboBox _template = new() { Margin = new Thickness(0, 4, 0, 14), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240 };
    readonly StackPanel _panes = new();

    public string WorkspaceName => _name.Text.Trim();
    public string TemplateId => (_template.SelectedItem as LayoutTemplate ?? LayoutTemplates.Get(null)).Id;
    public List<string> Homes => _boxes.Select(b => b.Text.Trim()).ToList();

    public WorkspaceDialog(string title, string name, string templateId, IEnumerable<string> homes) : base(title, 680)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        _name.Text = name;
        _initialHomes = homes.ToList();
        _template.ItemsSource = LayoutTemplates.All;
        _template.SelectionChanged += (_, _) => RebuildRows();
        _template.SelectedItem = LayoutTemplates.Get(templateId);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T("Nazwa obszaru")));
        body.Children.Add(_name);
        body.Children.Add(Label(L.T("Układ paneli")));
        body.Children.Add(Steady.Choice(_template));
        body.Children.Add(Label(L.T("Foldery domowe paneli (przycisk ⌂ w panelu wraca do nich)")));
        body.Children.Add(new ScrollViewer { Content = _panes, Height = 250, Margin = new Thickness(0, 6, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(Buttons(Primary(L.T("Zapisz"), Save), Cancel()));
        Status.Clear(); // miejsce na błąd
        SetBody(body);

        Loaded += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
    }

    void RebuildRows()
    {
        if (_template.SelectedItem is not LayoutTemplate t) return;
        var current = _boxes.Count > 0 ? Homes : _initialHomes;
        _panes.Children.Clear(); // układ: lista przewija się w polu o stałej wysokości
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

                var text = Label(label);
                text.VerticalAlignment = VerticalAlignment.Center;
                var box = new TextBox { Text = path };
                var pick = new Button { Content = L.T("Wybierz…"), Margin = new Thickness(6, 0, 0, 0) };
                pick.Click += (_, _) => Pick(box);

                Grid.SetColumn(box, 1);
                Grid.SetColumn(pick, 2);
                grid.Children.Add(text);
                grid.Children.Add(box);
                grid.Children.Add(pick);
                _panes.Children.Add(grid);
                _boxes.Add(box);
                n++;
            }
        }
    }

    void Pick(TextBox box)
    {
        if (FolderPickerDialog.Pick(this, L.T("Wybierz folder startowy panelu"), box.Text) is { } folder) box.Text = folder;
    }

    void Save()
    {
        if (WorkspaceName.Length == 0)
        {
            Status.Warn(L.T("Podaj nazwę obszaru."));
            _name.Focus();
            return;
        }
        if (Homes.Any(h => h.Length == 0))
        {
            Status.Warn(L.T("Wybierz folder dla każdego panelu."));
            return;
        }
        if (Homes.FirstOrDefault(h => !Directory.Exists(h)) is { } missing)
        {
            Status.Warn(L.T($"Folder nie istnieje:\n{missing}") + "\n" + L.T("Popraw ścieżkę albo utwórz folder."),
                (L.T("Utwórz folder"), () => Create(missing)));
            return;
        }
        DialogResult = true;
    }

    void Create(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Status.Clear();
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się utworzyć folderu:\n{ex.Message}"));
        }
    }
}
