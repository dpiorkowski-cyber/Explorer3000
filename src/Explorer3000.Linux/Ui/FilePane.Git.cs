using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Git w panelu (3.0, B4.2): nazwa gałęzi przy ścieżce i znaczniki stanu przy nazwach na liście. Stan liczy w tle
/// <see cref="GitStatus"/> (bez uruchamiania czegokolwiek z cudzego repozytorium); tylko foldery na dysku.
/// </summary>
public sealed partial class FilePane
{
    Border _gitChip = null!;
    TextBlock _gitText = null!;
    GitFolder? _git;
    string? _gitPath;
    bool _gitRunning, _gitAgain;

    /// <summary>Pasek ścieżki z miejscem na nazwę gałęzi po prawej.</summary>
    Control BuildPathRow()
    {
        _gitText = Look.Text("", 12);
        _gitText.TextTrimming = TextTrimming.CharacterEllipsis;
        _gitText.MaxWidth = 220;
        _gitText.VerticalAlignment = VerticalAlignment.Center;
        _gitChip = new Border
        {
            Child = _gitText,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Stroke,
            Padding = new Thickness(8, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
            IsVisible = false,
        };
        DockPanel.SetDock(_gitChip, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _gitChip, _pathBox } };
    }

    /// <summary>Znacznik przy nazwie: M zmieniony, A dodany, U nowy, D usunięty, R przemianowany, ! konflikt.</summary>
    static TextBlock GitMark()
    {
        var mark = new TextBlock { FontSize = 11, FontWeight = FontWeight.Bold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        mark.Bind(TextBlock.TextProperty, new Binding(nameof(FileItem.Git)) { Converter = GitMarkText });
        mark.Bind(TextBlock.ForegroundProperty, new Binding(nameof(FileItem.Git)) { Converter = GitMarkBrush });
        mark.Bind(ToolTip.TipProperty, new Binding(nameof(FileItem.Git)) { Converter = GitMarkTip });
        return mark;
    }

    static readonly IValueConverter GitMarkText = new FuncValueConverter<GitState?, string?>(s => s switch
    {
        GitState.Modified => "M",
        GitState.Added => "A",
        GitState.Untracked => "U",
        GitState.Deleted => "D",
        GitState.Renamed => "R",
        GitState.Conflicted => "!",
        _ => null,
    });

    static readonly IValueConverter GitMarkBrush = new FuncValueConverter<GitState?, IBrush?>(s => s switch
    {
        GitState.Added or GitState.Untracked => Look.Ok,
        GitState.Deleted or GitState.Conflicted => Look.Error,
        GitState.Renamed => Look.Accent,
        _ => Look.Warning,
    });

    static readonly IValueConverter GitMarkTip = new FuncValueConverter<GitState?, string?>(s => s switch
    {
        GitState.Modified => L.T("git: zmieniony"),
        GitState.Added => L.T("git: dodany"),
        GitState.Untracked => L.T("git: nowy, jeszcze niedodany"),
        GitState.Deleted => L.T("git: usunięty"),
        GitState.Renamed => L.T("git: przemianowany"),
        GitState.Conflicted => L.T("git: konflikt do rozwiązania"),
        _ => null,
    });

    bool GitFolderHere => !IsPlace && !IsRemote && !IsArchive && !Gvfs.Contains(State.CurrentPath);

    void ShowGit(string? branch, bool detached = false, int ahead = 0, int behind = 0)
    {
        _gitChip.IsVisible = branch != null;
        if (branch == null) return;
        _gitText.Text = "git " + branch + (ahead > 0 ? $" ↑{ahead}" : "") + (behind > 0 ? $" ↓{behind}" : "");
        ToolTip.SetTip(_gitChip, (detached ? L.T($"Bez gałęzi (odłączony HEAD): {branch}") : L.T($"Gałąź git: {branch}"))
            + (ahead > 0 || behind > 0 ? "\n" + L.T($"Przed serwerem: {ahead}, za serwerem: {behind}") : ""));
    }

    /// <summary>Po wczytaniu folderu: zapamiętany stan od razu (bez mrugania), świeży w tle. Naraz działa jeden odczyt.</summary>
    async void RefreshGit()
    {
        var path = State.CurrentPath;
        if (!PathUtil.SamePath(path, _gitPath) || !GitFolderHere)
        {
            _git = null;
            _gitPath = null;
            ShowGit(null);
        }
        else ApplyGit();
        if (!GitFolderHere) return;
        if (_gitRunning)
        {
            _gitAgain = true;
            return;
        }
        _gitRunning = true;
        try
        {
            do
            {
                _gitAgain = false;
                path = State.CurrentPath;
                if (!GitFolderHere) break;
                if (_gitPath == null)
                {
                    // Gałąź z pliku HEAD jest od razu; stan plików wymaga uruchomienia gita.
                    var head = await Task.Run(() => GitStatus.FindRoot(path) is { } root ? GitStatus.Head(root) : null);
                    if (!PathUtil.SamePath(path, State.CurrentPath)) { _gitAgain = true; continue; }
                    if (head is var (branch, detached)) ShowGit(branch, detached);
                    else continue;
                }
                var read = await Task.Run(() => GitStatus.Read(path));
                if (!PathUtil.SamePath(path, State.CurrentPath)) { _gitAgain = true; continue; }
                _gitPath = path;
                _git = read;
                if (read != null) ShowGit(read.Branch, read.Detached, read.Ahead, read.Behind);
                ApplyGit();
            }
            while (_gitAgain);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write(ex, path); }
        finally { _gitRunning = false; }
    }

    void ApplyGit()
    {
        foreach (var item in _folderItems) item.Git = _git?.StateOf(item.Name);
    }
}
