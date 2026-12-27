using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public class SandboxPreviewTests
{
    [Theory]
    [InlineData("a.PDF", SandboxPreview.Media.Pdf)]
    [InlineData("film.mkv", SandboxPreview.Media.Video)]
    [InlineData("kod.ts", null)]
    [InlineData("b.png", null)]
    public void Kind_comes_from_the_extension(string name, SandboxPreview.Media? media) => Assert.Equal(media, SandboxPreview.KindOf(name));

    [Fact]
    public void Missing_programs_are_listed() =>
        Assert.Equal(new[] { "pdftoppm", "prlimit" }, SandboxPreview.Missing(SandboxPreview.Media.Pdf, p => p == "bwrap" ? "/usr/bin/bwrap" : null));

    [Fact]
    public void Sandbox_has_no_network_and_sees_only_the_one_file()
    {
        var args = SandboxPreview.SandboxArgs("/home/x/Umowa.PDF", "/tmp/wynik", out var inside, p => p == "/lib" ? "usr/lib" : null);
        Assert.Equal("/in/plik.pdf", inside);
        Assert.Contains("--unshare-all", args);
        Assert.DoesNotContain("--share-net", args);
        Assert.Equal(1, args.Count(a => a == "--bind")); // zapis tylko do folderu na wynik
        Assert.Equal("/tmp/wynik", args[args.IndexOf("--bind") + 1]);
        Assert.DoesNotContain("/home/x", args);
        Assert.Contains("--symlink", args);
    }

    [Fact]
    public void Blocked_sandbox_gives_the_reason_from_bwrap()
    {
        List<string>? asked = null;
        CapturedProcess? Refused(string program, IEnumerable<string> args)
        {
            asked = args.ToList();
            return new CapturedProcess(1, "", "bwrap: setting up uid map: Permission denied\n", true);
        }
        Assert.Equal("bwrap: setting up uid map: Permission denied", SandboxPreview.Check("/usr/bin/bwrap", Refused, _ => null));
        Assert.Contains("--unshare-all", asked!); // ta sama piaskownica co przy podglądzie
        Assert.Equal("/usr/bin/true", asked![^1]);
        Assert.Equal("bwrap: 3", SandboxPreview.Check("/usr/bin/bwrap", (_, _) => new CapturedProcess(3, "", "", true), _ => null));
    }

    [Fact]
    public void Working_or_unknown_sandbox_is_not_reported_as_blocked()
    {
        Assert.Null(SandboxPreview.Check("/usr/bin/bwrap", (_, _) => new CapturedProcess(0, "", "", true), _ => null));
        Assert.Null(SandboxPreview.Check("/usr/bin/bwrap", (_, _) => null, _ => null)); // nie ruszył albo nie zdążył
        Assert.Null(SandboxPreview.Check(null, (_, _) => throw new InvalidOperationException(), _ => null)); // brak bwrap zgłasza Missing
    }

    [Fact]
    public void Probe_output_is_read()
    {
        var (w, h, d) = SandboxPreview.ParseProbe("width=1920\nheight=1080\nduration=3725.4\n");
        Assert.Equal((1920, 1080), (w, h));
        Assert.Equal("1:02:05", SandboxPreview.DurationText(d!.Value));
        Assert.Null(SandboxPreview.ParseProbe("duration=N/A").Duration);
    }

    /// <summary>Prawdziwe programy w prawdziwej piaskownicy. Bez nich (albo gdy system nie pozwala) test nic nie sprawdza.</summary>
    [Fact]
    public void Real_pdf_and_video_render_inside_the_sandbox()
    {
        if (!OperatingSystem.IsLinux() || SandboxPreview.Missing(SandboxPreview.Media.Video).Count > 0 || SandboxPreview.Missing(SandboxPreview.Media.Pdf).Count > 0) return;
        if (ProcessCapture.Run("bwrap", ["--unshare-all", "--ro-bind", "/", "/", "true"], TimeSpan.FromSeconds(10)) is not { ExitCode: 0 }) return;
        var dir = Directory.CreateTempSubdirectory("e3k-podglad-test-").FullName;
        try
        {
            var video = Path.Combine(dir, "klip.mp4");
            var made = ProcessCapture.Run("ffmpeg", ["-loglevel", "error", "-f", "lavfi", "-i", "color=c=red:s=320x240:d=6", "-y", video], TimeSpan.FromSeconds(60));
            Assert.Equal(0, made!.ExitCode);
            using (var r = SandboxPreview.Render(video, 160))
            {
                Assert.NotNull(r);
                Assert.Equal((320, 240), (r.Width, r.Height));
                Assert.Equal(6, (int)Math.Round(r.Duration!.Value.TotalSeconds));
                Assert.Equal(160, Preview.ImageSize(r.Image)!.Value.Width);
            }
            var pdf = Path.Combine(dir, "strona.pdf");
            File.WriteAllText(pdf, Pdf);
            using (var r = SandboxPreview.Render(pdf, 200))
            {
                Assert.NotNull(r);
                Assert.Equal(200, r.Width);
            }
            var bad = Path.Combine(dir, "zepsuty.pdf");
            File.WriteAllText(bad, "to nie jest PDF");
            Assert.Null(SandboxPreview.Render(bad, 200));
        }
        finally { Directory.Delete(dir, true); }
    }

    const string Pdf = "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 100 140]>>endobj\ntrailer<</Root 1 0 R>>\n";
}
