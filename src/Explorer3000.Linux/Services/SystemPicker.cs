using Avalonia.Platform.Storage;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Systemowe okna wyboru pliku, jedyne miejsce, z którego program je otwiera. Przy haśle głównym pamięć programu jest
/// chroniona i portal XDG odrzuca wtedy jego prośby, dlatego każda idzie przez <see cref="ProcessHardening.AllowPortalAsync{T}"/>.
/// Nie wołać <c>StorageProvider.OpenFilePickerAsync</c> ani <c>SaveFilePickerAsync</c> wprost.
/// </summary>
static class SystemPicker
{
    public static Task<IReadOnlyList<IStorageFile>> OpenAsync(this IStorageProvider storage, FilePickerOpenOptions options) =>
        ProcessHardening.AllowPortalAsync(() => storage.OpenFilePickerAsync(options));

    public static Task<IStorageFile?> SaveAsync(this IStorageProvider storage, FilePickerSaveOptions options) =>
        ProcessHardening.AllowPortalAsync(() => storage.SaveFilePickerAsync(options));
}
