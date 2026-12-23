using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public class AuditAndroidTests
{
    static readonly string[] Enabled = { "contacts", "sms" };

    static List<string> Delete(int keep, string[] parts, params (string Name, string[]? Saved)[] newestFirst)
    {
        var map = newestFirst.ToDictionary(s => s.Name, s => s.Saved);
        return PhoneBackupRules.SnapshotsToDelete(newestFirst.Select(s => s.Name).ToList(), keep, newestFirst[0].Name, parts, n => map[n]);
    }

    [Fact]
    public void Retention_keeps_the_last_copy_of_a_part_that_stopped_working()
    {
        // Android sam odbiera uprawnienie „Kontakty” - kolejne kopie ich nie mają, a stare nie mogą zniknąć.
        var delete = Delete(2, Enabled,
            ("d5", new[] { "sms" }), ("d4", new[] { "sms" }), ("d3", new[] { "sms" }),
            ("d2", new[] { "contacts", "sms" }), ("d1", new[] { "contacts", "sms" }));
        Assert.Equal(new[] { "d3", "d1" }, delete);
    }

    [Fact]
    public void Retention_with_all_parts_saved_keeps_only_the_newest()
    {
        var delete = Delete(2, Enabled,
            ("d4", new[] { "contacts", "sms" }), ("d3", null), ("d2", new[] { "contacts", "sms" }), ("d1", new[] { "contacts", "sms" }));
        Assert.Equal(new[] { "d3", "d1" }, delete);
    }

    [Fact]
    public void Retention_does_not_protect_a_part_the_user_turned_off()
    {
        var delete = Delete(1, new[] { "sms" }, ("d2", new[] { "sms" }), ("d1", new[] { "contacts", "sms" }));
        Assert.Equal(new[] { "d1" }, delete);
    }

    [Fact]
    public void Retention_never_deletes_the_current_snapshot()
    {
        Assert.Empty(Delete(1, Enabled, ("d1", null)));
    }

    /// <summary>Prawdziwy dysk bez rozróżniania wielkości liter (jak pamięć telefonu, exFAT): <c>tools/test-fs.sh</c>.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rename_of_letter_case_only_works_on_a_case_insensitive_disk(bool folder)
    {
        if (Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR") is not { } disk) return;
        var root = Path.Combine(disk, "t" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        string from = Path.Combine(root, "foto"), to = Path.Combine(root, "Foto");
        if (folder) Directory.CreateDirectory(from);
        File.WriteAllText(folder ? Path.Combine(from, "a.txt") : from, "a");
        Assert.True(Path.Exists(to), "E3K_CASEFOLD_DIR rozróżnia wielkość liter");

        PathUtil.Move(from, to);

        Assert.Equal(new[] { "Foto" }, Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName));
        Assert.Equal("a", File.ReadAllText(folder ? Path.Combine(to, "a.txt") : to));

        // Inny element pod tą nazwą nadal nie jest zastępowany.
        var other = Path.Combine(root, "inny");
        File.WriteAllText(other, "b");
        Assert.Throws<IOException>(() => PathUtil.Move(other, from));
        Assert.Equal("b", File.ReadAllText(other));
        Assert.Equal("a", File.ReadAllText(folder ? Path.Combine(to, "a.txt") : to));
    }

    // Obie części tej drogi osobno, na zwykłym dysku.
    [Fact]
    public void Case_variant_is_own_entry_only_without_a_second_file_of_that_name()
    {
        using var dir = new TempDir();
        var lower = Path.Combine(dir.Path, "foto");
        var upper = Path.Combine(dir.Path, "Foto");
        Directory.CreateDirectory(lower);
        Assert.True(PathUtil.IsOwnCaseVariant(lower, upper));
        Assert.False(PathUtil.IsOwnCaseVariant(lower, lower));
        Assert.False(PathUtil.IsOwnCaseVariant(lower, Path.Combine(dir.Path, "inne")));
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(upper);
        Assert.False(PathUtil.IsOwnCaseVariant(lower, upper));
    }

    [Fact]
    public void Rename_through_temporary_name_leaves_no_leftover_and_never_replaces()
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "foto");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");

        PathUtil.MoveThroughTemporaryName(folder, Path.Combine(dir.Path, "Foto"));
        Assert.Equal(new[] { "Foto" }, Directory.EnumerateFileSystemEntries(dir.Path).Select(Path.GetFileName));
        Assert.Equal("a", File.ReadAllText(Path.Combine(dir.Path, "Foto", "a.txt")));

        var one = Path.Combine(dir.Path, "jeden");
        var two = Path.Combine(dir.Path, "dwa");
        File.WriteAllText(one, "1");
        File.WriteAllText(two, "2");
        Assert.Throws<IOException>(() => PathUtil.MoveThroughTemporaryName(one, two));
        Assert.Equal("1", File.ReadAllText(one));
        Assert.Equal("2", File.ReadAllText(two));
        Assert.Equal(3, Directory.EnumerateFileSystemEntries(dir.Path).Count());
    }

    sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("e3k-audit-android-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
