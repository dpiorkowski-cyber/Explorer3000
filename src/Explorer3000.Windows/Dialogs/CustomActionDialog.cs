using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Models;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Definicja własnej akcji menu kontekstowego.</summary>
public sealed class CustomActionDialog : DialogBase
{
    readonly CustomAction _a;
    readonly TextBox _name = new();
    readonly TextBox _program = new();
    readonly TextBox _args = new();
    readonly TextBox _workDir = new();
    readonly TextBox _exts = new();
    readonly ComboBox _appliesTo = new();
    readonly ComboBox _multi = new();
    readonly CheckBox _admin = new() { Content = L.T("Uruchom jako administrator") };
    readonly CheckBox _hide = new() { Content = L.T("Ukryj okno konsoli") };
    readonly CheckBox _confirm = new() { Content = L.T("Zapytaj przed uruchomieniem") };

    static readonly (string Id, string Label)[] AppliesOptions =
    {
        ("files", L.T("Pliki")), ("folders", L.T("Foldery")), ("both", L.T("Pliki i foldery")), ("background", L.T("Puste miejsce w folderze")),
    };

    static readonly (string Id, string Label)[] MultiOptions =
    {
        ("each", L.T("Osobno dla każdego zaznaczonego")), ("once", L.T("Raz dla wszystkich ({paths})")),
    };

    public CustomAction Result => _a;

    public CustomActionDialog(CustomAction action) : base(L.T("Własna akcja"), 680)
    {
        _a = action.Clone();
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        foreach (var (_, label) in AppliesOptions) _appliesTo.Items.Add(label);
        foreach (var (_, label) in MultiOptions) _multi.Items.Add(label);

        _name.Text = _a.Name;
        _program.Text = _a.Program;
        _args.Text = _a.Arguments;
        _workDir.Text = _a.WorkingDirectory;
        _exts.Text = _a.Extensions;
        _appliesTo.SelectedIndex = Math.Max(0, Array.FindIndex(AppliesOptions, o => o.Id == _a.AppliesTo));
        _multi.SelectedIndex = Math.Max(0, Array.FindIndex(MultiOptions, o => o.Id == _a.MultiMode));
        _admin.IsChecked = _a.RunAsAdmin;
        _hide.IsChecked = _a.HideWindow;
        _confirm.IsChecked = _a.Confirm;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        void Row(string label, FrameworkElement control, FrameworkElement? extra = null)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Label(label, secondary: true);
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(0, 5, 10, 5);
            control.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(l, r);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            if (extra != null)
            {
                extra.Margin = new Thickness(6, 4, 0, 4);
                Grid.SetRow(extra, r);
                Grid.SetColumn(extra, 2);
                grid.Children.Add(extra);
            }
        }

        var browse = new Button { Content = L.T("Przeglądaj…") };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = L.T("Programy|*.exe;*.cmd;*.bat;*.ps1|Wszystkie pliki|*.*"), Title = L.T("Wybierz program") };
            if (dlg.ShowDialog(this) == true) _program.Text = dlg.FileName;
        };

        Row(L.T("Nazwa w menu"), _name);
        Row(L.T("Program"), _program, browse);
        Row(L.T("Argumenty"), _args);
        Row(L.T("Folder roboczy"), _workDir);
        Row(L.T("Pokazuj dla"), _appliesTo);
        Row(L.T("Tylko rozszerzenia"), _exts);
        Row(L.T("Wiele zaznaczonych"), _multi);

        var help = Label(L.T("Zmienne: {path} zaznaczony element · {paths} wszystkie zaznaczone (w cudzysłowach) · {dir} bieżący folder · {name} · {nameNoExt} · {ext}. Rozszerzenia oddziel średnikiem, np. .exe;.dll (puste = wszystkie)."), secondary: true, size: 12);
        help.Margin = new Thickness(0, 8, 0, 8);

        var checks = new StackPanel();
        checks.Children.Add(_admin);
        checks.Children.Add(_hide);
        checks.Children.Add(_confirm);

        var examples = new Button { Content = L.T("Przykłady ▾") };
        examples.Click += (_, _) => ShowExamples(examples);

        var ok = new Wpf.Ui.Controls.Button { Content = L.T("Zapisz"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => Save();
        var why = Steady.Line(Label("", secondary: true, size: 12));
        why.Margin = new Thickness(0, 8, 0, 0);
        void Check()
        {
            why.Text = string.IsNullOrWhiteSpace(_name.Text) ? L.T("Wpisz nazwę, pod którą akcja ma być w menu.")
                : string.IsNullOrWhiteSpace(_program.Text) ? L.T("Wpisz program, który akcja ma uruchomić.") : "";
            Pieces.Enable(ok, why.Text.Length == 0, why.Text);
        }
        _name.TextChanged += (_, _) => Check();
        _program.TextChanged += (_, _) => Check();
        Check();
        var cancel = new Button { Content = L.T("Anuluj"), IsCancel = true, MinWidth = 90 };

        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(ok);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        footer.Children.Add(examples);
        examples.HorizontalAlignment = HorizontalAlignment.Left;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(grid);
        body.Children.Add(help);
        body.Children.Add(checks);
        body.Children.Add(why);
        body.Children.Add(footer);
        SetBody(body);

        Loaded += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
    }

    void ShowExamples(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, string name, string program, string args, string applies, string exts = "", string multi = "each", bool hide = false, bool admin = false)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) =>
            {
                _name.Text = name;
                _program.Text = program;
                _args.Text = args;
                _workDir.Text = "{dir}";
                _exts.Text = exts;
                _appliesTo.SelectedIndex = Array.FindIndex(AppliesOptions, o => o.Id == applies);
                _multi.SelectedIndex = Array.FindIndex(MultiOptions, o => o.Id == multi);
                _hide.IsChecked = hide;
                _admin.IsChecked = admin;
            };
            cm.Items.Add(mi);
        }
        Add(L.T("Otwórz w VS Code"), L.T("Otwórz w VS Code"), "code", "\"{path}\"", "both", hide: true);
        Add(L.T("sigcheck: wersja, podpis, sumy kontrolne"), "sigcheck", "cmd.exe", "/k sigcheck -a -h \"{path}\"", "files", ".exe;.dll;.sys");
        Add(L.T("strings: napisy ze środka programu"), "strings", "cmd.exe", "/k strings -n 6 \"{path}\" | more", "files");
        Add(L.T("Mój skrypt PowerShell na zaznaczonych"), L.T("Mój skrypt"), "powershell.exe", "-NoExit -File \"C:\\skrypty\\skrypt.ps1\" {paths}", "both", multi: "once");
        Add(L.T("PowerShell tutaj jako administrator"), "PowerShell (admin)", "powershell.exe", "-NoExit -Command Set-Location -LiteralPath '{dir}'", "background", admin: true);
        cm.IsOpen = true;
    }

    void Save()
    {
        _a.Name = _name.Text.Trim();
        _a.Program = _program.Text.Trim();
        _a.Arguments = _args.Text;
        _a.WorkingDirectory = string.IsNullOrWhiteSpace(_workDir.Text) ? "{dir}" : _workDir.Text.Trim();
        _a.Extensions = _exts.Text.Trim();
        _a.AppliesTo = AppliesOptions[Math.Max(0, _appliesTo.SelectedIndex)].Id;
        _a.MultiMode = MultiOptions[Math.Max(0, _multi.SelectedIndex)].Id;
        _a.RunAsAdmin = _admin.IsChecked == true;
        _a.HideWindow = _hide.IsChecked == true;
        _a.Confirm = _confirm.IsChecked == true;
        DialogResult = true;
    }
}
