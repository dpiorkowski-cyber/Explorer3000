using Explorer3000.Models;

namespace Explorer3000.Models
{
    /// <summary>Sortowanie zapamiętane dla jednego folderu.</summary>
    public sealed class FolderSort
    {
        public string By { get; set; } = "Modified";
        public bool Descending { get; set; } = true;
    }
}

namespace Explorer3000.Services
{
    /// <summary>
    /// Które sortowanie obowiązuje w folderze: zapamiętane ręcznie dla tego folderu (klik w nagłówek, w dowolnym
    /// panelu i obszarze roboczym), a jeśli takiego nie ma - domyślne z górnego paska.
    /// </summary>
    public static class SortPrefs
    {
        /// <summary>Pozycje listy „Sortowanie” na górnym pasku.</summary>
        public static readonly IReadOnlyList<(string Label, string Short, string By, bool Descending)> Presets = new[]
        {
            (L.T("Data modyfikacji: najnowsze"), L.T("Najnowsze"), "Modified", true),
            (L.T("Data modyfikacji: najstarsze"), L.T("Najstarsze"), "Modified", false),
            (L.T("Nazwa: A → Z"), "A → Z", "Name", false),
            (L.T("Nazwa: Z → A"), "Z → A", "Name", true),
            (L.T("Rozmiar: największe"), L.T("Największe"), "Size", true),
            (L.T("Rozmiar: najmniejsze"), L.T("Najmniejsze"), "Size", false),
            (L.T("Typ: A → Z"), L.T("Typ"), "Type", false),
            (L.T("Data utworzenia: najnowsze"), L.T("Utworzone"), "Created", true),
        };

        /// <summary>Krótka nazwa domyślnego sortowania na przycisk.</summary>
        public static string ShortLabel(AppConfig cfg) =>
            Presets.FirstOrDefault(p => p.By == cfg.DefaultSortBy && p.Descending == cfg.DefaultSortDescending).Short ?? cfg.DefaultSortBy;

        public static bool IsValidKey(string? key) =>
            key is "Name" or "Modified" or "Type" or "Size" or "Created" or "Attributes" or "Folder" or "Match"
            || (key != null && FileItem.AnalystKeys.Contains(key));

        /// <summary>Kierunek po pierwszym kliknięciu w nagłówek: daty i rozmiary od największych, tekst od A.</summary>
        public static bool NaturalDescending(string key) => key is "Modified" or "Size" or "Created" or "Ads" or "Entropy";

        public static (string By, bool Descending) For(AppConfig cfg, string? folder)
        {
            if (!string.IsNullOrEmpty(folder) && cfg.FolderSorts.TryGetValue(Key(folder), out var s))
                return (s.By, s.Descending);
            return (cfg.DefaultSortBy, cfg.DefaultSortDescending);
        }

        /// <summary>Zapamiętuje ręczny wybór dla folderu. Wybór równy domyślnemu usuwa wpis (folder znów idzie za domyślnym).</summary>
        public static void Remember(AppConfig cfg, string folder, string by, bool descending)
        {
            if (string.IsNullOrEmpty(folder)) return;
            var key = Key(folder);
            if (by == cfg.DefaultSortBy && descending == cfg.DefaultSortDescending)
                cfg.FolderSorts.Remove(key);
            else
                cfg.FolderSorts[key] = new FolderSort { By = by, Descending = descending };
        }

        public static void Forget(AppConfig cfg, string folder) => cfg.FolderSorts.Remove(Key(folder));

        public static bool HasOwn(AppConfig cfg, string? folder) =>
            !string.IsNullOrEmpty(folder) && cfg.FolderSorts.ContainsKey(Key(folder));

        public static void SetDefault(AppConfig cfg, string by, bool descending)
        {
            cfg.DefaultSortBy = by;
            cfg.DefaultSortDescending = descending;
            // Wpisy identyczne z nowym domyślnym nie są już potrzebne.
            foreach (var k in cfg.FolderSorts.Where(kv => kv.Value.By == by && kv.Value.Descending == descending).Select(kv => kv.Key).ToList())
                cfg.FolderSorts.Remove(k);
        }

        // Adres serwera bez Path.GetFullPath: doklejał bieżący katalog procesu i wybór ginął po uruchomieniu skądinąd.
        static string Key(string folder) => KnownPaths.IsVirtualPlace(folder) ? folder
            : RemotePath.IsRemote(folder) ? folder.TrimEnd('/') : PathUtil.Normalize(folder);
    }
}
