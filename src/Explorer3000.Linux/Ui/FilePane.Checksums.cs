using Avalonia.Controls;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Sumy kontrolne w panelu: sprawdzanie listy i tworzenie nowej.</summary>
public sealed partial class FilePane
{
    /// <summary>Lista sum sprawdza swój folder; zwykły plik o takiej nazwie otwiera się jak każdy inny.</summary>
    static async Task OpenChecksumsAsync(string path)
    {
        if (!await ChecksumWindow.TryOpenAsync(path)) await OpenWith.OpenAsync(path);
    }

    void VerifyChecksums()
    {
        if (SingleSelected is { IsDirectory: false } list && Checksums.IsList(list.Name)) _ = OpenChecksumsAsync(list.FullPath);
        else App.Ops.Status(L.T("Zaznacz listę sum, np. SHA256SUMS albo plik .sha256"));
    }

    void CreateChecksums()
    {
        if (SelectedPaths.Count > 0 && TopLevel.GetTopLevel(this) is MainWindow window) _ = ChecksumUi.CreateAsync(window, SelectedPaths);
        else App.Ops.Status(L.T("Zaznacz pliki, dla których chcesz zapisać sumy"));
    }
}
