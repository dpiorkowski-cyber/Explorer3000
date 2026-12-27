using System.IO;
using System.Windows;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Git w panelu: nazwa gałęzi przy ścieżce i znaczniki stanu przy nazwach na liście. Stan liczy w tle
/// <see cref="GitStatus"/> (bez uruchamiania czegokolwiek z cudzego repozytorium); tylko foldery na dysku.
/// </summary>
public partial class FilePane
{
    GitFolder? _git;
    string? _gitPath;
    bool _gitRunning, _gitAgain;

    bool GitFolderHere => !IsThisPc && !IsRemote && !IsArchive && Path.IsPathFullyQualified(State.CurrentPath);

    void ShowGit(string? branch, bool detached = false, int ahead = 0, int behind = 0)
    {
        GitChip.Visibility = branch == null ? Visibility.Collapsed : Visibility.Visible;
        if (branch == null) return;
        GitText.Text = "git " + branch + (ahead > 0 ? $" ↑{ahead}" : "") + (behind > 0 ? $" ↓{behind}" : "");
        GitChip.ToolTip = (detached ? L.T($"Bez gałęzi (odłączony HEAD): {branch}") : L.T($"Gałąź git: {branch}"))
            + (ahead > 0 || behind > 0 ? "\n" + L.T($"Przed serwerem: {ahead}, za serwerem: {behind}") : "");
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
