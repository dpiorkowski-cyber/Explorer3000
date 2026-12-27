using System.Windows;
using Explorer3000.Dialogs;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>Sumy kontrolne w panelu: sprawdzanie listy i tworzenie nowej.</summary>
public partial class FilePane
{
    /// <summary>Lista sum sprawdza swój folder; zwykły plik o takiej nazwie otwiera się jak każdy inny.</summary>
    public async Task OpenChecksumsAsync(string path)
    {
        if (!await ChecksumDialog.TryOpenAsync(path)) StartFile(path);
    }

    void VerifyChecksums()
    {
        if (SingleSelected is { IsDirectory: false } list && Checksums.IsList(list.Name)) _ = OpenChecksumsAsync(list.FullPath);
        else App.Ops.Status(L.T("Zaznacz listę sum, np. SHA256SUMS albo plik .sha256"));
    }

    public void CreateChecksums()
    {
        if (SelectedPaths.Count > 0 && Window.GetWindow(this) is MainWindow window) _ = ChecksumUi.CreateAsync(window, SelectedPaths);
        else App.Ops.Status(L.T("Zaznacz pliki, dla których chcesz zapisać sumy"));
    }
}
