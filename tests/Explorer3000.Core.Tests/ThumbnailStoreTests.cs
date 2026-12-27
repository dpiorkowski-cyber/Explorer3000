using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public class ThumbnailStoreTests
{
    // Najmniejszy poprawny PNG 1×1.
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [Fact]
    public void The_name_follows_the_freedesktop_example() =>
        Assert.Equal("c6ee772d9e49320e97ec29a7eb5b1697.png", ThumbnailStore.NameFor("file:///home/jens/photos/me.png"));

    [Theory]
    [InlineData(64, "normal", 128)]
    [InlineData(200, "large", 256)]
    [InlineData(400, "x-large", 512)]
    public void Slot_depends_on_the_size(int px, string folder, int size) => Assert.Equal((folder, size), ThumbnailStore.SlotFor(px));

    [Fact]
    public void Text_fields_are_added_with_valid_checksums()
    {
        var made = ThumbnailStore.WithText(Png, ("Thumb::URI", "file:///a"))!;
        var chunks = Chunks(made).ToList();
        Assert.Equal(new[] { "IHDR", "IDAT", "tEXt", "IEND" }, chunks.Select(c => c.Type));
        Assert.All(chunks, c => Assert.True(c.CrcOk, c.Type));
        Assert.Equal("Thumb::URI\0file:///a", System.Text.Encoding.Latin1.GetString(chunks[2].Body));
        Assert.Null(ThumbnailStore.WithText([1, 2, 3], ("a", "b")));
    }

    [Fact]
    public void Saved_thumbnail_is_private_and_names_the_file()
    {
        var root = Directory.CreateTempSubdirectory("e3k-mini-").FullName;
        try
        {
            var cache = Path.Combine(root, "thumbnails");
            var path = Path.Combine(root, "film ą.mp4");
            Assert.True(ThumbnailStore.Save(cache, "large", path, Png, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
            var file = Path.Combine(cache, "large", ThumbnailStore.NameFor(ThumbnailStore.UriFor(path)));
            var text = string.Join("|", Chunks(File.ReadAllBytes(file)).Where(c => c.Type == "tEXt").Select(c => System.Text.Encoding.Latin1.GetString(c.Body)));
            Assert.Contains("Thumb::MTime\01767323045", text);
            Assert.Contains("film%20%C4%85.mp4", text);
            Assert.Single(Directory.GetFiles(Path.Combine(cache, "large")));
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        finally { Directory.Delete(root, true); }
    }

    static IEnumerable<(string Type, byte[] Body, bool CrcOk)> Chunks(byte[] png)
    {
        for (int at = 8; at + 12 <= png.Length;)
        {
            int length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var body = png.AsSpan(at + 8, length).ToArray();
            uint stored = (uint)((png[at + 8 + length] << 24) | (png[at + 9 + length] << 16) | (png[at + 10 + length] << 8) | png[at + 11 + length]);
            uint crc = 0xFFFFFFFF;
            foreach (byte b in png.AsSpan(at + 4, length + 4))
            {
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
            yield return (type, body, ~crc == stored);
            at += 12 + length;
        }
    }
}
