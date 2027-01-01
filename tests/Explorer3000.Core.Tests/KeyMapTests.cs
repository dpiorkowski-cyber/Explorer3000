using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Spis poleceń i skróty: domyślne zestawy, zgodność z klawiszami sprzed spisu, własne skróty użytkownika.</summary>
public class KeyMapTests
{
    static KeyChord K(string text) => KeyChord.Parse(text) ?? throw new ArgumentException(text);

    [Theory]
    [InlineData("Ctrl+Shift+P")]
    [InlineData("shift+control+p", "Ctrl+Shift+P")]
    [InlineData("Alt+Return", "Alt+Enter")]
    [InlineData("Back", "Backspace")]
    [InlineData("Prior", "PageUp")]
    [InlineData("D1", "1")]
    [InlineData("NumPad7", "Num7")]
    [InlineData("Ctrl+OemPlus", "Ctrl+Plus")]
    [InlineData("Alt+Add", "Alt+NumPlus")]
    [InlineData("F24")]
    public void Chord_reads_config_text_and_key_enum_names(string text, string? canonical = null)
    {
        Assert.Equal(canonical ?? text, K(text).ToString());
        Assert.Equal(K(text), K(K(text).ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("LeftCtrl")]
    [InlineData("Super+E")]
    [InlineData("F25")]
    [InlineData("Ctrl+Shift+")]
    [InlineData("bzdura")]
    public void Chord_rejects_what_it_does_not_know(string text) => Assert.Null(KeyChord.Parse(text));

    [Theory]
    [InlineData("A", false)]
    [InlineData("Shift+A", false)]
    [InlineData("1", false)]
    [InlineData("Num5", false)]
    [InlineData("Down", false)]
    [InlineData("Ctrl+Escape", false)]
    [InlineData("Alt+F4", false)]
    [InlineData("Ctrl+Alt+E", true, false)]
    [InlineData("Ctrl+Alt+F5", true)]
    [InlineData("Ctrl+A", true)]
    [InlineData("Ctrl+F4", true)]
    [InlineData("F4", true)]
    [InlineData("Space", true)]
    [InlineData("NumPlus", true)]
    [InlineData("Alt+Down", true)]
    public void Keys_needed_for_typing_and_moving_cannot_be_shortcuts(string text, bool linux, bool? windows = null)
    {
        Assert.Equal(linux, K(text).WhyNot(windows: false) == null);
        Assert.Equal(windows ?? linux, K(text).WhyNot(windows: true) == null);
    }

    [Fact]
    public void Registry_is_consistent()
    {
        Assert.Equal(AppCommands.All.Count, AppCommands.All.Select(c => c.Id).Distinct().Count());
        var constants = typeof(Cmd).GetFields().Where(f => f.Name != nameof(Cmd.WorkspaceNumber)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(constants.Order(), AppCommands.All.Where(c => !c.Id.StartsWith(Cmd.WorkspaceNumber) || !char.IsDigit(c.Id[^1])).Select(c => c.Id).Order());
        foreach (var c in AppCommands.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name));
            foreach (var key in c.Keys.Concat(c.CommanderKeys).Concat(c.Also))
            {
                Assert.Equal(key, KeyChord.Parse(key)?.ToString()); // zapis kanoniczny, inaczej literówka przeszłaby bez śladu
                Assert.Null(K(key).WhyNot(windows: true));
            }
        }
        // W obrębie jednego zestawu dwa polecenia nie chcą tego samego skrótu.
        foreach (var set in new Func<AppCommand, IEnumerable<string>>[] { c => c.Keys.Concat(c.Also), c => c.CommanderKeys })
            Assert.Empty(AppCommands.All.SelectMany(set).GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    // =====================================================================
    // Zgodność z obsługą klawiszy sprzed spisu poleceń (2.0.1), przepisaną warunek po warunku.
    // =====================================================================

    static string? OldWindow(string key, bool ctrl, bool shift, bool alt)
    {
        if (alt && !ctrl && !shift && key == "P") return Cmd.Preview;
        if (!ctrl || alt) return null;
        if (shift && key is "Left") return Cmd.LayoutPrevious;
        if (shift && key is "Right") return Cmd.LayoutNext;
        if (key == "B") return shift ? Cmd.Favorites : Cmd.Sidebar;
        if (key == "Z") return shift ? Cmd.Redo : Cmd.Undo;
        if (key == "Y" && !shift) return Cmd.Redo;
        if (key == "H" && !shift) return Cmd.Hidden;
        if (key == "A" && shift) return Cmd.Analyst;
        if (key == "Tab") return shift ? Cmd.WorkspacePrevious : Cmd.WorkspaceNext;
        if (key.Length == 1 && key[0] is >= '1' and <= '9') return Cmd.WorkspaceNumber + key;
        return null;
    }

    static string? OldCommander(string key, bool ctrl, bool shift, bool alt)
    {
        bool none = !ctrl && !shift && !alt, onlyShift = shift && !ctrl && !alt;
        return key switch
        {
            "R" when ctrl && !shift && !alt => Cmd.Refresh,
            "F3" when none => Cmd.Preview,
            "F4" when none => Cmd.Edit,
            "F5" when none => Cmd.CopyToOther,
            "F6" when none => Cmd.MoveToOther,
            "F6" when onlyShift => Cmd.Rename,
            "F7" when none => Cmd.NewFolder,
            "F8" when none => Cmd.Delete,
            "F8" when onlyShift => Cmd.DeletePermanently,
            _ => null,
        };
    }

    static string? OldList(string key, bool ctrl, bool shift, bool alt, CommandPlaces place)
    {
        bool files = place is CommandPlaces.Folder or CommandPlaces.Remote or CommandPlaces.Archive, trash = place == CommandPlaces.Trash;
        return key switch
        {
            "Enter" => alt ? Cmd.Properties : Cmd.Open,
            "Backspace" => Cmd.Up,
            "Left" when alt => Cmd.Back,
            "Right" when alt => Cmd.Forward,
            "Up" when alt => Cmd.Up,
            "F5" => Cmd.Refresh,
            "F9" => Cmd.Compute,
            "F2" when files => Cmd.Rename,
            "Delete" when files || trash => shift ? Cmd.DeletePermanently : Cmd.Delete,
            "F" when ctrl && !shift => Cmd.Search,
            "C" when ctrl && shift => Cmd.CopyPath,
            "C" when ctrl && (files || trash) => Cmd.Copy,
            "X" when ctrl && files => Cmd.Cut,
            "V" when ctrl && files => Cmd.Paste,
            "M" when ctrl && files => shift ? Cmd.PasteShortcut : Cmd.CreateShortcut,
            "N" when ctrl && shift && files => Cmd.NewFolder,
            "D" when ctrl && !shift && place == CommandPlaces.Folder => Cmd.AddFavorite,
            _ => null,
        };
    }

    /// <summary>Nowe skróty 3.0: tylko w miejscach, które wcześniej były wolne.</summary>
    static readonly HashSet<string> New = new() { "Ctrl+K", "Ctrl+Shift+P", "Ctrl+S", "Ctrl+A", "Ctrl+Shift+I", "Ctrl+L", "Ctrl+J", "F1", "F6", "Space" };
    static readonly HashSet<string> NewCommander = new() { "NumPlus", "NumMinus", "NumMultiply", "Alt+NumPlus", "Alt+F7", "Tab", "Shift+F4" };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shortcuts_from_before_the_registry_still_do_the_same(bool commander)
    {
        var map = new KeyMap(commander);
        var keys = Enumerable.Range('A', 26).Concat(Enumerable.Range('1', 9)).Select(c => ((char)c).ToString())
            .Concat(Enumerable.Range(1, 12).Select(i => "F" + i))
            .Concat(new[] { "Enter", "Backspace", "Left", "Right", "Up", "Down", "Delete", "Insert", "Tab", "Space", "Home", "End", "NumPlus", "NumMinus", "NumMultiply" });
        var seenNew = new HashSet<string>();
        foreach (var key in keys)
            foreach (var (ctrl, shift, alt) in new[] { (false, false, false), (false, true, false), (true, false, false), (true, true, false), (false, false, true) })
                foreach (var place in new[] { CommandPlaces.Folder, CommandPlaces.Remote, CommandPlaces.Archive, CommandPlaces.Trash, CommandPlaces.ThisPc })
                {
                    var chord = new KeyChord(key, ctrl, shift, alt);
                    var before = OldWindow(key, ctrl, shift, alt) ?? (commander ? OldCommander(key, ctrl, shift, alt) : null) ?? OldList(key, ctrl, shift, alt, place);
                    var found = map.Find(chord);
                    var now = found?.WorksIn(new CommandContext(place)) == true ? found.Id : null;
                    if (before == null && now != null && (New.Contains(chord.ToString()) || commander && NewCommander.Contains(chord.ToString())))
                    {
                        seenNew.Add(chord.ToString());
                        continue;
                    }
                    // Zestaw TC przejmował te klawisze wszędzie, także tam, gdzie nic nie robiły (nowy folder na liście dysków).
                    if (commander && now == null && OldCommander(key, ctrl, shift, alt) != null && place is CommandPlaces.ThisPc or CommandPlaces.Trash) continue;
                    // Alt+F5 odświeżał tylko dlatego, że nikt nie patrzył na Alt; teraz jest wolny albo pakuje. Tak samo Alt+F2, Alt+F9 i Alt+Delete.
                    if (alt && key is ("F2" or "F5" or "F9" or "Delete")) continue;
                    Assert.True(before == now, $"{chord} w {place}: było {before ?? "nic"}, jest {now ?? "nic"}");
                }
        Assert.Equal((commander ? New.Where(k => k != "F6").Concat(NewCommander) : New).Order(), seenNew.Order());
    }

    // =====================================================================
    // Własne skróty
    // =====================================================================

    static readonly Dictionary<string, List<string>> None = new();

    [Fact]
    public void Commander_set_wins_over_standard_keys_and_shows_what_is_left()
    {
        var plain = new KeyMap(false);
        var tc = new KeyMap(true);
        Assert.Equal("F5", plain.Text(Cmd.Refresh));
        Assert.Equal("Ctrl+R", tc.Text(Cmd.Refresh));
        Assert.Equal("F2, Shift+F6", tc.Text(Cmd.Rename));
        Assert.Equal("", plain.Text(Cmd.CopyToOther));
        Assert.Equal("F5", tc.Text(Cmd.CopyToOther));
        Assert.Equal("Paleta (Ctrl+K)", plain.Tip("Paleta", Cmd.Palette));
        Assert.Equal("Ctrl+K, Ctrl+Shift+P", tc.Text(Cmd.Palette));
        Assert.Equal("Bez skrótu", plain.Tip("Bez skrótu", Cmd.Home));
    }

    [Fact]
    public void Assigning_a_taken_key_moves_it_and_removing_gives_it_back()
    {
        var changes = new Dictionary<string, List<string>>();
        KeyChanges.Add(changes, false, Cmd.Terminal, K("F2"));
        var map = new KeyMap(false, changes);
        Assert.Equal(Cmd.Terminal, map.Find(K("F2"))!.Id);
        Assert.Equal("", map.Text(Cmd.Rename));

        KeyChanges.Add(changes, false, Cmd.Hidden, K("F2")); // teraz do kogoś trzeciego
        Assert.Equal(new[] { Cmd.Hidden }, changes.Keys);
        KeyChanges.Remove(changes, false, Cmd.Hidden, K("F2"));
        Assert.Empty(changes);
        Assert.Equal(Cmd.Rename, new KeyMap(false, changes).Find(K("F2"))!.Id);
    }

    [Fact]
    public void Default_key_can_be_turned_off_and_back_on()
    {
        var changes = new Dictionary<string, List<string>>();
        KeyChanges.Remove(changes, false, Cmd.Refresh, K("F5"));
        Assert.Equal(new[] { "-F5" }, changes[Cmd.Refresh]);
        var map = new KeyMap(false, changes);
        Assert.Null(map.Find(K("F5")));
        Assert.Null(map.Find(K("Ctrl+F5"))); // odmiany też
        KeyChanges.Add(changes, false, Cmd.Refresh, K("F5"));
        Assert.Empty(changes);

        KeyChanges.Add(changes, true, Cmd.Refresh, K("F5")); // w zestawie TC F5 należy do kopiowania
        Assert.Equal(new[] { "F5" }, changes[Cmd.Refresh]);
        Assert.Equal("F5, Ctrl+R", new KeyMap(true, changes).Text(Cmd.Refresh));
        Assert.Equal("", new KeyMap(true, changes).Text(Cmd.CopyToOther));
        KeyChanges.Reset(changes, Cmd.Refresh);
        Assert.Empty(changes);
    }

    [Fact]
    public void Unknown_commands_and_keys_in_config_are_kept_but_ignored()
    {
        var config = new AppConfig { KeyShortcuts = new() { ["nowe.polecenie"] = ["Ctrl+E"], [Cmd.Rename] = ["Super+Q", "Ctrl+E", ""], ["puste"] = [] } };
        config.Normalize();
        var map = new KeyMap(false, config.KeyShortcuts);
        Assert.Equal(Cmd.Rename, map.Find(K("Ctrl+E"))!.Id);
        KeyChanges.Add(config.KeyShortcuts, false, Cmd.Terminal, K("Ctrl+J"));
        Assert.Equal(new[] { "Super+Q", "Ctrl+E" }, config.KeyShortcuts[Cmd.Rename]);
        Assert.Equal(new[] { "Ctrl+E" }, config.KeyShortcuts["nowe.polecenie"]);
        Assert.False(config.KeyShortcuts.ContainsKey("puste"));
    }

    [Fact]
    public void Context_decides_what_the_palette_offers()
    {
        AppCommand C(string id) => AppCommands.Find(id)!;
        var empty = new CommandContext(CommandPlaces.Folder);
        var file = new CommandContext(CommandPlaces.Folder, 1, 1);
        Assert.False(C(Cmd.Rename).Suits(empty));
        Assert.True(C(Cmd.Rename).Suits(file));
        Assert.True(C(Cmd.Rename).WorksIn(empty)); // klawisz działa dalej, najwyżej nic nie zrobi
        Assert.False(C(Cmd.Rename).Suits(file with { Place = CommandPlaces.Archive }));
        Assert.True(C(Cmd.Settings).Suits(new CommandContext(CommandPlaces.None)));
        Assert.False(C(Cmd.Refresh).Suits(new CommandContext(CommandPlaces.None)));
        Assert.False(C(Cmd.ZoomIn).WorksIn(file));
        Assert.True(C(Cmd.ZoomIn).WorksIn(file with { Thumbnails = true }));
        Assert.False(C(Cmd.Undo).Suits(file));
        Assert.True(C(Cmd.MoveToOther).Suits(file with { OtherPane = true }));
        Assert.False(C(Cmd.MoveToOther).Suits(file with { OtherPane = true, Place = CommandPlaces.Trash }));
    }

    /// <summary>Szare polecenie w palecie ma powiedzieć, co zrobić. Bez powodu wyglądałoby na zepsute.</summary>
    [Fact]
    public void Command_that_does_nothing_now_says_why()
    {
        AppCommand C(string id) => AppCommands.Find(id)!;
        var folder = new CommandContext(CommandPlaces.Folder);
        foreach (var need in Enum.GetValues<Needs>().Where(n => n != Needs.None))
            Assert.Contains(AppCommands.All, c => (c.Needs & need) != 0); // warunek, którego nikt nie używa, jest do usunięcia
        foreach (var place in new[] { CommandPlaces.None, CommandPlaces.Folder, CommandPlaces.Remote, CommandPlaces.Archive, CommandPlaces.Trash, CommandPlaces.ThisPc })
            foreach (var c in AppCommands.All.Where(c => !c.HiddenInPalette))
            {
                var context = new CommandContext(place) { TemporaryWorkspace = true };
                Assert.Equal(c.Suits(context), c.Blocked(context) == null);
                if (!c.WorksIn(context)) Assert.NotNull(c.Blocked(context));
                if (c.Needs != Needs.None && place is CommandPlaces.None) Assert.False(string.IsNullOrWhiteSpace(c.Blocked(context)) && c.Needs is not Needs.AtMostOne);
            }
        Assert.Equal("Najpierw zaznacz plik albo folder.", C(Cmd.Rename).Blocked(folder));
        Assert.Equal("Działa w koszu.", C(Cmd.Restore).Blocked(folder));
        Assert.Equal("Zaznacz jeden plik.", C(Cmd.Hash).Blocked(folder with { Selected = 2, SelectedFiles = 2 }));
        Assert.Equal("Na serwerze nie działa, tylko w folderze na dysku.", C(Cmd.Hash).Blocked(folder with { Place = CommandPlaces.Remote }));
        Assert.Null(C(Cmd.Pack).Blocked(folder with { Place = CommandPlaces.Remote, Selected = 1 }));
        Assert.Null(C(Cmd.Back).Blocked(folder with { CanBack = true }));
    }
}
