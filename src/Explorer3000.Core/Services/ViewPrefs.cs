using Explorer3000.Models;

namespace Explorer3000.Services
{
    /// <summary>Widok wybrany dla folderu (faza 1.5, D5 i D6): miniatury zamiast listy, miniatury plików z serwera.</summary>
    public sealed class FolderView
    {
        /// <summary>Miniatury zamiast listy szczegółów.</summary>
        public bool Thumbs { get; set; }
        /// <summary>Folder na serwerze: pobieraj obrazy na miniatury (domyślnie nie - każdy plik trzeba pobrać).</summary>
        public bool RemoteThumbs { get; set; }
    }

    /// <summary>
    /// Widok lista / miniatury zapamiętany dla folderu, jak sortowanie (<see cref="SortPrefs"/>): domyślnie lista wszędzie,
    /// miniatury włączane ręcznie. Rozmiar miniatur jest jeden dla całego programu (<see cref="AppConfig.ThumbSize"/>).
    /// </summary>
    public static class ViewPrefs
    {
        public const int MinSize = 64, MaxSize = 256, DefaultSize = 128;
        const int MaxEntries = 2000;

        /// <summary>Rozszerzenia obrazów, które program umie zmniejszyć sam (miniatury z serwera, Linux bez miniatur systemu).</summary>
        public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico",
        };

        /// <summary>Największy obraz z serwera pobierany na miniaturę.</summary>
        public const long MaxRemoteImageBytes = 25L * 1024 * 1024;

        public static bool IsImage(string name) => ImageExtensions.Contains(Path.GetExtension(name));

        public static bool Thumbs(AppConfig cfg, string? folder) =>
            !string.IsNullOrEmpty(folder) && cfg.FolderViews.TryGetValue(Key(folder), out var v) && v.Thumbs;

        public static bool RemoteThumbs(AppConfig cfg, string? folder) =>
            !string.IsNullOrEmpty(folder) && cfg.FolderViews.TryGetValue(Key(folder), out var v) && v.RemoteThumbs;

        public static void SetThumbs(AppConfig cfg, string folder, bool on) => Update(cfg, folder, v => v.Thumbs = on);

        public static void SetRemoteThumbs(AppConfig cfg, string folder, bool on) => Update(cfg, folder, v => v.RemoteThumbs = on);

        static void Update(AppConfig cfg, string folder, Action<FolderView> change)
        {
            if (string.IsNullOrEmpty(folder) || KnownPaths.IsVirtualPlace(folder)) return;
            var key = Key(folder);
            var v = cfg.FolderViews.TryGetValue(key, out var old) ? old : new FolderView();
            change(v);
            // Domyślny widok (lista, bez pobierania) nie potrzebuje wpisu.
            if (!v.Thumbs && !v.RemoteThumbs) cfg.FolderViews.Remove(key);
            else
            {
                cfg.FolderViews[key] = v;
                if (cfg.FolderViews.Count > MaxEntries) cfg.FolderViews.Remove(cfg.FolderViews.Keys.First());
            }
        }

        public static int ClampSize(int size) => Math.Clamp(size, MinSize, MaxSize);

        static string Key(string folder) => RemotePath.IsRemote(folder) ? folder.TrimEnd('/') : PathUtil.Normalize(folder);
    }
}
