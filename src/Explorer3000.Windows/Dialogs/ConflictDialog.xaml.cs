using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using Explorer3000.Services;

namespace Explorer3000.Dialogs;

public partial class ConflictDialog : Wpf.Ui.Controls.FluentWindow
{
    readonly List<ConflictRow> _rows;

    public ConflictDialog(List<TransferStep> conflicts, int totalSteps, string targetDir)
    {
        InitializeComponent();
        Title = L.T("Pliki już istnieją");
        _rows = conflicts.Select(s => new ConflictRow(s, targetDir)).ToList();
        Rows.ItemsSource = _rows;
        HeaderText.Text = conflicts.Count == 1
            ? L.T("1 plik już istnieje w folderze docelowym. Pozostałe elementy zostaną obsłużone bez pytania.")
            : L.T($"{conflicts.Count} plików z {totalSteps} już istnieje w folderze docelowym. Pozostałe elementy zostaną obsłużone bez pytania.");
    }

    void SetAll(Func<ConflictRow, ConflictChoice> pick)
    {
        foreach (var r in _rows) r.Choice = pick(r);
    }

    void OnlyOlder_Click(object sender, RoutedEventArgs e) =>
        SetAll(r => r.SourceNewer ? ConflictChoice.Replace : ConflictChoice.Skip);
    void ReplaceAll_Click(object sender, RoutedEventArgs e) => SetAll(_ => ConflictChoice.Replace);
    void SkipAll_Click(object sender, RoutedEventArgs e) => SetAll(_ => ConflictChoice.Skip);
    void KeepBoth_Click(object sender, RoutedEventArgs e) => SetAll(_ => ConflictChoice.KeepBoth);

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

public sealed class ConflictRow : INotifyPropertyChanged
{
    static readonly string[] AllOptions = { L.T("Zastąp"), L.T("Pomiń"), L.T("Zachowaj oba") };

    readonly TransferStep _step;

    public ConflictRow(TransferStep step, string targetDir)
    {
        _step = step;
        Name = PathUtil.Printable(Path.GetRelativePath(targetDir, step.Dest));
        SourceNewer = step.SourceModified > step.DestModified;
        SourceInfo = $"{step.SourceModified:dd.MM.yyyy HH:mm} · {Fmt.Size(step.SourceSize)}" + (SourceNewer ? L.T(" · nowszy") : "");
        DestInfo = $"{step.DestModified:dd.MM.yyyy HH:mm} · {Fmt.Size(step.DestSize)}" + (step.DestModified > step.SourceModified ? L.T(" · nowszy") : "");
    }

    public string Name { get; }
    public string SourceInfo { get; }
    public string DestInfo { get; }
    public bool SourceNewer { get; }
    public string[] Options => AllOptions;

    public ConflictChoice Choice
    {
        get => _step.Choice;
        set
        {
            _step.Choice = value;
            OnChanged(nameof(Action));
        }
    }

    public string Action
    {
        get => _step.Choice switch
        {
            ConflictChoice.Replace => AllOptions[0],
            ConflictChoice.Skip => AllOptions[1],
            _ => AllOptions[2],
        };
        set
        {
            _step.Choice = value == AllOptions[0] ? ConflictChoice.Replace
                : value == AllOptions[1] ? ConflictChoice.Skip
                : ConflictChoice.KeepBoth;
            OnChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
