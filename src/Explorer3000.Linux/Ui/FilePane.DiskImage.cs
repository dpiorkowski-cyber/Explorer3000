using Avalonia.Controls;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Obraz dysku (<c>.img</c>, <c>.dd</c>, <c>.raw</c>) otwierany jak folder, tylko do odczytu.</summary>
public sealed partial class FilePane
{
    async Task OpenDiskImageAsync(string path, DiskImageKind kind)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        if (kind == DiskImageKind.NtfsClone)
        {
            App.Ops.Warn(L.T($"„{Path.GetFileName(path)}” to kopia zapisana przez ntfsclone w jego własnym formacie. Nie da się jej otworzyć wprost, najpierw trzeba ją odtworzyć do zwykłego obrazu (potrzeba tyle miejsca, ile miał cały dysk):\n\nntfsclone --restore-image --output dysk.img „{Path.GetFileName(path)}”"));
            return;
        }
        if (await Drives.MountImageAsync(owner, path) is { } root) NavigateTo(root);
    }
}
