using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Przejmij dysk…” (<see cref="DriveTakeover"/>): katalog główny dysku ext4 / btrfs… należący do roota dostaje
/// użytkownika jako właściciela (<c>pkexec chown uid:gid -- punkt</c>, systemowe okno hasła). Tylko ten jeden folder -
/// podfoldery i pliki zostają bez zmian. Wejścia: menu dysku w pasku bocznym i komunikat o braku uprawnień.
/// </summary>
public static class DriveTakeoverUi
{
    [DllImport("libc", SetLastError = true)] static extern int access(string path, int mode);
    [DllImport("libc")] static extern uint getuid();
    [DllImport("libc")] static extern uint getgid();
    const int W_OK = 2;

    /// <summary>Montowanie z <paramref name="path"/>, którego katalog główny warto przejąć (nie da się w nim pisać). Null = nie dotyczy.</summary>
    public static MountLine? Candidate(string path)
    {
        if (!OperatingSystem.IsLinux() || Desktop.Which("pkexec") == null) return null;
        try
        {
            if (DriveTakeover.MountOf(path, MountTable.Read()) is not { } m) return null;
            if (!DriveTakeover.Applies(m.FsType, m.Root, Environment.UserName)) return null;
            return access(m.Root, W_OK) != 0 ? m : null;
        }
        catch { return null; }
    }

    /// <summary>Pyta i przejmuje. True = katalog główny jest już zapisywalny.</summary>
    public static async Task<bool> OfferAsync(Window owner, MountLine m)
    {
        var name = Path.GetFileName(m.Root);
        if (!await Dialogs.Confirm(owner, L.T("Przejmij dysk"),
                L.T($"Katalog główny dysku „{name}” ({m.FsType}) należy do administratora (root), więc nie możesz w nim zapisywać.\n\nWłaścicielem folderu {m.Root} zostanie {Environment.UserName}. Zmienia się tylko ten jeden folder - podfoldery i pliki zostają bez zmian. Potrzebne hasło administratora."),
                L.T("Przejmij"), L.T("Anuluj")))
            return false;
        var (code, error) = await Task.Run(() => Chown(m.Root));
        // pkexec: 126 = anulowane okno hasła, 127 = brak uprawnień / agenta polkit.
        if (code == 126) return false;
        if (code != 0 || access(m.Root, W_OK) != 0)
        {
            App.Ops.Warn(L.T($"Nie udało się przejąć {m.Root} (kod {code}).\n{error}"));
            return false;
        }
        App.Ops.Status(L.T($"Dysk „{name}”: możesz już zapisywać w {m.Root}."));
        return true;
    }

    static (int Code, string Error) Chown(string root)
    {
        try
        {
            var psi = new ProcessStartInfo("pkexec") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            // Stałe argumenty, ścieżka po „--” (nie zostanie wzięta za opcję); bez -R.
            foreach (var a in new[] { "chown", $"{getuid()}:{getgid()}", "--", root }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEndAsync();
            p.WaitForExit();
            return (p.ExitCode, err.Wait(1000) ? err.Result.Trim() : "");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
