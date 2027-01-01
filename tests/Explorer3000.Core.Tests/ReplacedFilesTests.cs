using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Zastąpione pliki trafiają do kosza i wracają po „Cofnij”, a okno „Pliki już istnieją” mówi, ile to kosztuje.</summary>
public sealed class ReplacedFilesTests : IDisposable
{
    const long GB = 1L << 30;

    readonly string _dir = Directory.CreateTempSubdirectory("e3k-zast-").FullName;
    readonly FreedesktopTrash _trash;
    readonly string A, B;

    public ReplacedFilesTests()
    {
        A = Path.Combine(_dir, "A");
        B = Path.Combine(_dir, "B");
        Directory.CreateDirectory(A);
        Directory.CreateDirectory(B);
        _trash = new FreedesktopTrash { HomeTrash = Path.Combine(_dir, "kosz"), MountRoots = () => ["/", _dir], Uid = 1234, Now = () => new DateTime(2026, 12, 30, 9, 0, 0) };
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    static string Make(string path, string text)
    {
        File.WriteAllText(path, text);
        return path;
    }

    TransferResult Replace(string source, bool move, bool keep = true, ReplacedTrash? trash = null)
    {
        var plan = Transfer.Plan([source], B, move, default);
        plan.KeepReplaced = keep;
        plan.Trash = trash ?? _trash.ForReplaced();
        foreach (var s in plan.Steps) s.Choice = ConflictChoice.Replace;
        return Transfer.Execute(plan, null, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replaced_file_goes_to_trash_and_undo_brings_it_back(bool move)
    {
        string source = Make(Path.Combine(A, "umowa.txt"), "nowa"), dest = Make(Path.Combine(B, "umowa.txt"), "stara");
        var done = Replace(source, move);

        Assert.Empty(done.Errors);
        Assert.Equal("nowa", File.ReadAllText(dest));
        Assert.Equal("stara", File.ReadAllText(Assert.Single(_trash.List()).TrashedPath));
        Assert.Equal((true, " (stare wersje są w koszu, Ctrl+Z je przywraca)"), TransferWords.UndoPromise(move, done.Completed));

        var undone = Transfer.Undo(move, done.Completed, _trash.ForReplaced());
        Assert.Empty(undone.Errors);
        Assert.Equal((1, 0), (undone.Restored, undone.Skipped));
        Assert.Equal("stara", File.ReadAllText(dest));
        Assert.Equal("nowa", File.ReadAllText(source));
        Assert.Empty(_trash.List());
    }

    [Fact]
    public void Without_trash_the_old_file_is_gone_as_before()
    {
        string source = Make(Path.Combine(A, "film.mkv"), "nowy"), dest = Make(Path.Combine(B, "film.mkv"), "stary");
        var done = Replace(source, move: false, keep: false);

        Assert.Empty(done.Errors);
        Assert.Equal("nowy", File.ReadAllText(dest));
        Assert.Empty(_trash.List());
        Assert.False(TransferWords.UndoPromise(false, done.Completed).Offer);
    }

    /// <summary>Kosz odmówił: nic nie wolno zastąpić, bo stara wersja przepadłaby wbrew wyborowi.</summary>
    [Fact]
    public void When_trash_fails_the_old_file_stays()
    {
        string source = Make(Path.Combine(A, "umowa.txt"), "nowa"), dest = Make(Path.Combine(B, "umowa.txt"), "stara");
        var broken = new ReplacedTrash(_ => throw new IOException("brak miejsca"), _ => "", _ => false);
        var done = Replace(source, move: true, trash: broken);

        Assert.Single(done.Errors);
        Assert.Equal("stara", File.ReadAllText(dest));
        Assert.Equal("nowa", File.ReadAllText(source));
        Assert.Equal(["umowa.txt"], Directory.GetFiles(B).Select(f => Path.GetFileName(f)!)); // bez resztek po kopiowaniu
    }

    /// <summary>Opróżniony kosz: „Cofnij” nie rusza nowego pliku, bo nie ma już czego przywrócić.</summary>
    [Fact]
    public void Undo_after_emptied_trash_leaves_the_new_file()
    {
        string source = Make(Path.Combine(A, "umowa.txt"), "nowa"), dest = Make(Path.Combine(B, "umowa.txt"), "stara");
        var done = Replace(source, move: false);
        _trash.Empty();

        var undone = Transfer.Undo(false, done.Completed, _trash.ForReplaced());
        Assert.Equal((0, 1), (undone.Restored, undone.Skipped));
        Assert.Equal("nowa", File.ReadAllText(dest));
    }

    [Fact]
    public void Trash_room_is_known_only_where_the_trash_is_on_the_same_disk()
    {
        var room = _trash.RoomFor(B);
        Assert.True(room.Exists);
        Assert.InRange(room.Free, 0, room.Total);
        Assert.Equal(TrashRoom.None, _trash.RoomFor(Path.Combine(_dir, "nie ma")));
        if (Directory.Exists("/dev/shm")) // inny dysk bez własnego kosza: kopia przez dyski to nie kosz
            Assert.Equal(TrashRoom.None, new FreedesktopTrash { HomeTrash = _trash.HomeTrash, MountRoots = () => ["/", _dir], Uid = 1234 }.RoomFor("/dev/shm"));
    }

    static TransferStep Conflict(string name, int sourceDay, int destDay, long size = 1000) => new()
    {
        Source = "/a/" + name, Dest = "/b/" + name, IsConflict = true, SourceSize = size, DestSize = size,
        SourceModified = new DateTime(2026, 12, sourceDay), DestModified = new DateTime(2026, 12, destDay),
    };

    static ConflictTable Table(TrashRoom room, bool wanted = true, long size = 1000) =>
        new([Conflict("nowszy", 9, 3, size), Conflict("starszy", 3, 9, size), Conflict("ten sam", 5, 5, size)], 3, "/b", room, wanted);

    [Fact]
    public void Button_and_rows_say_what_will_happen()
    {
        var t = Table(new(true, 100 * GB, 200 * GB));
        t.ReplaceOlder();
        Assert.Equal("Zastąp 1, pomiń 2", t.Action);
        t.Rows[2].Choice = (int)ConflictChoice.KeepBoth;
        Assert.Equal("Zastąp 1, pomiń 1, zachowaj oba 1", t.Action);
        Assert.Equal((" · nowszy", ""), (t.Rows[0].SourceMark, t.Rows[0].DestMark));
        Assert.Equal(("", " · nowszy"), (t.Rows[1].SourceMark, t.Rows[1].DestMark));
        Assert.EndsWith("ta sama data i rozmiar", t.Rows[2].DestSize);
        Assert.False(t.Rows[2].SourceNewer || t.Rows[2].DestNewer);

        t.SetAll(ConflictChoice.Skip);
        Assert.Equal("Pomiń 3", t.Action);
        Assert.False(t.CanKeep); // nic nie zostanie zastąpione
    }

    /// <summary>Mały dysk: program sam nie zapycha go starymi wersjami, ale użytkownik może zdecydować inaczej.</summary>
    [Fact]
    public void Keeping_old_versions_turns_itself_off_only_when_it_would_fill_the_disk()
    {
        ConflictTable Ready(TrashRoom room, bool wanted, long size)
        {
            var t = Table(room, wanted, size);
            t.SetAll(ConflictChoice.Replace);
            return t;
        }
        var roomy = Ready(new(true, 100 * GB, 200 * GB), true, GB);
        Assert.Equal((true, true, false), (roomy.Keep, roomy.CanKeep, roomy.KeepWarns));

        var tight = Ready(new(true, 20 * GB, 200 * GB), true, 3 * GB); // zostałoby 11 GB z 200, stare wersje to 9 GB
        Assert.Equal((false, true, true), (tight.Keep, tight.CanKeep, tight.KeepWarns));
        tight.SetKeep(true);
        Assert.Equal((true, true), (tight.Keep, tight.KeepWarns));

        Assert.True(Ready(new(true, 5 * GB, 200 * GB), true, 1000).Keep); // prawie pełny dysk, ale to trzy małe pliki
        Assert.False(Ready(new(true, 100 * GB, 200 * GB), false, GB).Keep); // tak ustawiono w programie
        Assert.False(Ready(new(true, GB, 200 * GB), true, 3 * GB).CanKeep); // nie zmieszczą się
        Assert.False(Ready(TrashRoom.None, true, GB).CanKeep);
        Assert.False(Ready(new(true, 100 * GB, 200 * GB, Limit: 2 * GB), true, GB).CanKeep); // Kosz Windows ma własny limit na dysk
        Assert.True(Ready(new(true, 100 * GB, 200 * GB, Limit: 4 * GB), true, GB).Keep);
    }
}
