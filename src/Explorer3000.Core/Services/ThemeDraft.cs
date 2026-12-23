using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Zmiany w oknie „Kolory programu” przed zapisem: wybór motywu, podmienione kolory, nazwy i usunięte motywy.
/// Ustawienia zmienia dopiero <see cref="SaveTo"/>. Gotowego motywu się nie nadpisuje: pierwsza zmiana robi z niego własny.
/// </summary>
public sealed class ThemeDraft
{
    readonly AppConfig _draft;

    public ThemeDraft(AppConfig config)
    {
        _draft = new AppConfig { ColorTheme = config.ColorTheme, ColorThemes = config.ColorThemes.Select(t => t.Copy()).ToList() };
        if (ThemeColors.Find(_draft, _draft.ColorTheme) == null) _draft.ColorTheme = "";
    }

    /// <summary>Gotowe i własne, pierwszy jest domyślny.</summary>
    public List<ColorTheme> Themes => ThemeColors.All(_draft);

    public ColorTheme Current => ThemeColors.Find(_draft, _draft.ColorTheme) ?? BuiltInThemes.All[0];

    public bool IsOwn => !ThemeColors.IsBuiltIn(Current.Id);

    public void Select(string id) => _draft.ColorTheme = ThemeColors.Find(_draft, id) == null ? "" : id;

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
    public void Import(ColorTheme theme) => Add(theme.Copy(), ThemeColors.NameOf(theme));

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
    }

    public void SaveTo(AppConfig config)
    {
        config.ColorTheme = _draft.ColorTheme;
        config.ColorThemes = _draft.ColorThemes;
    }
}
