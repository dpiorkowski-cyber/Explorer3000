using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class ClipboardUrisTests
{
    [Fact]
    public void Addresses_that_are_not_local_files_are_counted_not_dropped_silently()
    {
        var (paths, skipped) = ClipboardUris.Split(new[]
        {
            "file:///home/u/za%C5%BC%C3%B3%C5%82%C4%87%20%231.txt", "file://localhost/tmp/a/",
            "sftp://jan@serwer/dane/x.txt", "sftp://jan@serwer/dane/y.txt", "smb://nas/share/z", "file://inny-komputer/etc/passwd",
        });
        Assert.Equal(new[] { "/home/u/zażółć #1.txt", "/tmp/a" }, paths);
        Assert.Equal(4, skipped.Count);

        var message = ClipboardUris.Describe(skipped);
        Assert.Contains("4", message);
        Assert.Contains("sftp://", message);
        Assert.Contains("smb://", message);
        Assert.DoesNotContain("jan", message); // bez nazw użytkowników i serwerów
    }

    [Fact]
    public void Skipped_addresses_can_be_found_in_the_kde_list_or_in_text()
    {
        // Dolphin: pełna lista w application/x-kde4-urilist; system przyjął 1 z 3.
        Assert.Equal(new[] { "sftp://h/a", "mtp:/Telefon/b" }, ClipboardUris.Missing(new[] { "file:///tmp/x", "sftp://h/a", "mtp:/Telefon/b" }, 1));
        Assert.Empty(ClipboardUris.Missing(new[] { "trash:/x", "file:///tmp/y" }, 2));

        Assert.Equal(new[] { "sftp://h/a" }, ClipboardUris.Foreign("/tmp/x\r\nsftp://h/a\nfile:///tmp/y\nzwykły tekst: nie adres\n"));
    }

    [Fact]
    public void Nothing_skipped_means_no_message() => Assert.Equal("", ClipboardUris.Describe(Array.Empty<string>()));
}
