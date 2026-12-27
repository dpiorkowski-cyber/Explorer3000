using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Obrazy dysków: udisks podłącza plik jako dysk tylko do odczytu (<c>loop-setup -r</c>), bez hasła administratora.
/// Obraz się przy tym nie zmienia ani o bajt. Po odmontowaniu odłącza się sam.
/// </summary>
public static partial class Drives
{
    /// <summary>Obrazy w trakcie otwierania (dwuklik, drugi panel). Tylko w wątku okna.</summary>
    static readonly HashSet<string> OpeningImages = new(StringComparer.Ordinal);

    /// <summary>Podłącza obraz i montuje jego partycję. Zwraca punkt montowania albo null (komunikat już pokazany).</summary>
    public static async Task<string?> MountImageAsync(Window owner, string file)
    {
        var name = Path.GetFileName(file);
        if (Desktop.Which("udisksctl") == null)
        {
            App.Ops.Warn(L.T("Do otwarcia obrazu dysku potrzebny jest program udisksctl (pakiet udisks2)."));
            return null;
        }
        if (!OpeningImages.Add(file)) return null;
        string? own = null; // podłączony tym razem przez nas
        bool mounted = false;
        try
        {
            App.Ops.Status(L.T($"Podłączanie obrazu: {name}…"));
            var loop = (await Task.Run(() => DiskImages.LoopsOf(file))).FirstOrDefault();
            if (loop == null)
            {
                var (code, output) = await RunAsync("udisksctl", ["loop-setup", "-r", "-f", file]);
                loop = own = (await Task.Run(() => DiskImages.LoopsOf(file))).FirstOrDefault();
                if (loop == null)
                {
                    App.Ops.Status("");
                    App.Ops.Warn(L.T($"Nie udało się podłączyć obrazu {name} (kod {code}):\n{output.Trim()}"));
                    return null;
                }
            }
            var volumes = await WaitForVolumesAsync(loop);
            App.Ops.Status("");
            if (volumes.Count == 0)
            {
                App.Ops.Warn(L.T($"W obrazie {name} nie ma partycji, którą da się otworzyć."));
                return null;
            }
            var volume = volumes[0];
            if (volumes.Count > 1)
            {
                int chosen = await Dialogs.Choose(owner, L.T("Obraz dysku"), L.T($"W obrazie {name} jest kilka partycji. Którą otworzyć?"),
                    volumes.Select(v => string.IsNullOrWhiteSpace(v.Label) ? BlockDevices.DisplayName(v, Fmt.Size) : $"{v.Label} ({Fmt.Size(v.Size)})").ToArray());
                if (chosen < 0) return null;
                volume = volumes[chosen];
            }
            var root = volume.IsMounted ? volume.MountPoints[0]
                : volume.IsLocked ? await MountAsync(owner, volume)
                : await MountImageVolumeAsync(name, volume);
            if (root == null) return null;
            mounted = true;
            await Udisks.ReleaseLoopWhenUnusedAsync(loop);
            App.Ops.Status(L.T($"Obraz {name} jest otwarty tylko do odczytu"));
            return root;
        }
        finally
        {
            OpeningImages.Remove(file);
            // Nic nie zamontowano: podłączony obraz tylko by zawadzał. Zajęty (np. otwarty LUKS) zostaje, bo udisks odmówi.
            if (own != null && !mounted) await RunAsync("udisksctl", ["loop-delete", "-b", own]);
        }
    }

    /// <summary>Partycje obrazu. System rozpoznaje je chwilę po podłączeniu, więc pustą listę trzeba potwierdzić.</summary>
    static async Task<List<BlockDevice>> WaitForVolumesAsync(string loop)
    {
        List<BlockDevice> last = [];
        for (int i = 0; i < 12; i++)
        {
            var all = await Task.Run(All);
            var now = DiskImages.Volumes(all, loop);
            // Dwa takie same odczyty z kolei: partycje pojawiają się po jednej.
            if (now.Count > 0 && now.Count == last.Count && all.Where(d => d.Disk == loop && d.Path != loop).All(d => d.FsType != null)) return now;
            last = now;
            await Task.Delay(i < 2 ? 200 : 400);
        }
        return last;
    }

    static async Task<string?> MountImageVolumeAsync(string image, BlockDevice volume)
    {
        var label = BlockDevices.DisplayName(volume, Fmt.Size);
        App.Ops.Status(L.T($"Montowanie: {label}…"));
        try
        {
            string error = "";
            foreach (var options in new[] { null, DiskImages.RetryOptions(volume.FsType) }.Distinct())
            {
                var (_, output) = await RunAsync("udisksctl", ["mount", "-b", volume.Path, .. options == null ? Array.Empty<string>() : ["-o", options]]);
                if (await Task.Run(() => Find(volume.Path)) is { IsMounted: true } now) return now.MountPoints[0];
                if (error.Length == 0) error = output.Trim();
            }
            App.Ops.Status("");
            App.Ops.Warn(L.T($"Nie udało się otworzyć partycji {label} z obrazu {image}:\n{error}"));
            return null;
        }
        finally { App.Ops.Status(""); }
    }
}
