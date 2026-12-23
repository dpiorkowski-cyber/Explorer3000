using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Zmiany w oknie „Kolory programu” przed zapisem: wybór motywu, podmienione kolory, nazwy i usunięte motywy.
/// Ustawienia i katalog motywów (<see cref="ThemeStore"/>) zmienia dopiero <see cref="SaveTo"/>. Gotowego motywu się nie nadpisuje: pierwsza zmiana robi z niego własny.
/// </summary>
public sealed class ThemeDraft
{
    readonly AppConfig _draft;
    readonly Dictionary<string, ColorTheme> _before;

    public ThemeDraft(AppConfig config)
    {
        var own = ThemeColors.Own(config).ToList();
        _before = own.ToDictionary(t => t.Id);
        _draft = new AppConfig
        {
            ColorTheme = config.ColorTheme, ColorThemes = own.Select(t => t.Copy()).ToList(), ThemeBackgroundDim = config.ThemeBackgroundDim,
            BackgroundSource = config.BackgroundSource, BackgroundPicture = config.BackgroundPicture, BackgroundTiled = config.BackgroundTiled, BackgroundDim = config.BackgroundDim,
        };
        if (Find(_draft.ColorTheme) == null) _draft.ColorTheme = "";
    }

    /// <summary>Gotowe i własne, pierwszy jest domyślny.</summary>
    public List<ColorTheme> Themes => BuiltInThemes.All.Concat(_draft.ColorThemes).ToList();

    ColorTheme? Find(string id) => Themes.FirstOrDefault(t => t.Id == id);

    public ColorTheme Current => Find(_draft.ColorTheme) ?? BuiltInThemes.All[0];

    /// <summary>Tło okna po zapisaniu tych zmian.</summary>
    public WindowBackground Background(string? unreadable = null) => WindowBackground.Of(_draft, Current, unreadable);

    public bool IsOwn => !ThemeColors.IsBuiltIn(Current.Id);

    public void Select(string id)
    {
        if (id == Current.Id) return;
        _draft.ColorTheme = Find(id) == null ? "" : id;
        WindowBackground.ThemeChosen(_draft, Current);
    }

    public ThemePalette Palette(bool dark) => ThemeColors.Palette(Current, dark);

    public void Set(ThemeSlot slot, bool dark, Argb color)
    {
        if (Palette(dark)[slot] == color) return;
        Editable().Colors(dark)[slot.ToString()] = color.ToString();
    }

    /// <summary>Kolor inny niż w motywie, z którego powstał ten własny.</summary>
    public bool IsChanged(ThemeSlot slot, bool dark) =>
        IsOwn && Current.Colors(dark).GetValueOrDefault(slot.ToString()) != Base.Colors(dark).GetValueOrDefault(slot.ToString());

    public void Reset(ThemeSlot slot, bool dark)
    {
        if (!IsChanged(slot, dark)) return;
        var colors = Current.Colors(dark);
        if (Base.Colors(dark).TryGetValue(slot.ToString(), out var original)) colors[slot.ToString()] = original;
        else colors.Remove(slot.ToString());
    }

    ColorTheme Base => BuiltInThemes.All.FirstOrDefault(t => t.Id == Current.BasedOn) ?? BuiltInThemes.All[0];

    ColorTheme Editable() => IsOwn ? Current : CopyAs(L.T($"{ThemeColors.NameOf(Current)} (własny)"));

    /// <summary>„Zapisz jako nowy”: obecne kolory pod nową nazwą. Motyw, z którego powstał, zostaje taki, jaki był.</summary>
    public void SaveAs(string name)
    {
        if (name.Trim() is { Length: > 0 } trimmed) CopyAs(trimmed);
    }

    ColorTheme CopyAs(string name)
    {
        var source = Current;
        var copy = source.Copy();
        copy.BasedOn = IsOwn ? source.BasedOn : source.Id;
        return Add(copy, name);
    }

    ColorTheme Add(ColorTheme theme, string name)
    {
        theme.Id = ColorTheme.NewId();
        theme.Name = UniqueName(name, theme.Id);
        _draft.ColorThemes.Add(theme);
        _draft.ColorTheme = theme.Id;
        return theme;
    }

    /// <summary>Dodaje motyw z pliku (<see cref="ThemeFile"/>) i go wybiera. Nic nie nadpisuje: zajęta nazwa dostaje numer.</summary>
    public void Import(ColorTheme theme) => WindowBackground.ThemeChosen(_draft, Add(theme.Copy(), ThemeColors.NameOf(theme)));

    /// <summary>Zmienia nazwę własnego motywu; zajęta dostaje numer, pusta nic nie zmienia.</summary>
    public void Rename(string name)
    {
        if (IsOwn && name.Trim() is { Length: > 0 } trimmed) Current.Name = UniqueName(trimmed, Current.Id);
    }

    string UniqueName(string name, string exceptId)
    {
        var taken = Themes.Where(t => t.Id != exceptId).Select(ThemeColors.NameOf).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(name)) return name;
        for (int i = 2; ; i++)
            if (!taken.Contains($"{name} {i}")) return $"{name} {i}";
    }

    /// <summary>Usuwa własny motyw i wraca do gotowego, z którego powstał.</summary>
    public void Remove()
    {
        if (!IsOwn) return;
        var (id, basis) = (Current.Id, Base.Id);
        _draft.ColorThemes.RemoveAll(t => t.Id == id);
        _draft.ColorTheme = basis;
        WindowBackground.ThemeChosen(_draft, Current);
    }

    /// <summary>
    /// Zapisuje zmienione motywy do katalogu motywów, a wybór do ustawień. Gdy pliku nie da się zapisać, rzuca wyjątek
    /// i ustawienia zostają takie, jak były.
    /// </summary>
    public void SaveTo(AppConfig config)
    {
        var kept = _draft.ColorThemes.Select(t => t.Id).ToHashSet();
        foreach (var theme in _draft.ColorThemes)
        {
            if (ThemeStore.IsStored(theme.Id) && _before.TryGetValue(theme.Id, out var before) && theme.SameAs(before)) continue;
            var id = ThemeStore.Save(theme);
            if (_draft.ColorTheme == theme.Id) _draft.ColorTheme = id;
            theme.Id = id;
        }
        foreach (var id in _before.Keys.Where(id => ThemeStore.IsStored(id) && !kept.Contains(id))) ThemeStore.Delete(id);
        config.ColorThemes.Clear(); // są już w katalogu
        config.ColorTheme = _draft.ColorTheme;
        config.BackgroundSource = _draft.BackgroundSource;
        config.ThemeBackgroundDim = _draft.ThemeBackgroundDim;
    }
}
