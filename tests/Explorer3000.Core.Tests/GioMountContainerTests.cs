using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Rozmowa z prawdziwym gio / gvfs (podman, EXPLORER3000_CONTAINER_TESTS=1, sieć): serwer WebDAV (rclone)
/// z certyfikatem, któremu system nie ufa. Te same polecenia co w programie, tylko przez „podman exec”.
/// </summary>
public sealed class GioMountContainerTests
{
    static bool Enabled =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("EXPLORER3000_CONTAINER_TESTS") == "1" && File.Exists("/usr/bin/podman");

    static (int Code, string Output) Podman(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/podman") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(20)))
        {
            p.Kill(entireProcessTree: true);
            return (-1, "przekroczony czas: " + string.Join(' ', args));
        }
        return (p.ExitCode, output.Result + err.Result);
    }

    [Theory]
    [InlineData("docker.io/library/debian:stable", "apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq gvfs-daemons gvfs-backends libglib2.0-bin dbus rclone openssl")]
    [InlineData("docker.io/library/ubuntu:24.04", "apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq gvfs-daemons gvfs-backends libglib2.0-bin dbus rclone openssl")]
    [InlineData("registry.fedoraproject.org/fedora:latest", "dnf install -y -q gvfs glib2 dbus-daemon rclone openssl")]
    [InlineData("docker.io/library/archlinux:latest", "pacman -Syu --noconfirm --needed gvfs gvfs-dnssd glib2 dbus rclone openssl")]
    [InlineData("registry.opensuse.org/opensuse/tumbleweed:latest", "zypper -q --non-interactive --gpg-auto-import-keys install gvfs gvfs-backends glib2-tools dbus-1-daemon rclone openssl")]
    [InlineData("registry.opensuse.org/opensuse/leap:latest", "zypper -q --non-interactive --gpg-auto-import-keys install gvfs gvfs-backends glib2-tools dbus-1-daemon rclone openssl")]
    public async Task Untrusted_certificate_is_accepted_only_by_the_user_InContainer(string image, string install)
    {
        if (!Enabled) return;
        var name = "e3k-gio-" + Guid.NewGuid().ToString("N")[..10];
        var started = Podman("run", "-d", "--rm", "--name", name, image, "sleep", "1800");
        Assert.True(started.Code == 0, started.Output);
        try
        {
            string Sh(string script)
            {
                var (code, output) = Podman("exec", name, "bash", "-c", script);
                Assert.True(code == 0, $"[{script}] kod {code}:\n{output}");
                return output.Trim();
            }

            Sh(install);
            Sh("mkdir -p /tmp/srv /tmp/xdg && chmod 700 /tmp/xdg && echo plik > /tmp/srv/plik.txt && " +
               "openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj /CN=localhost -addext subjectAltName=DNS:localhost " +
               "-keyout /tmp/key.pem -out /tmp/cert.pem 2>/dev/null");
            Podman("exec", "-d", name, "rclone", "serve", "webdav", "/tmp/srv", "--addr", "127.0.0.1:8443",
                "--cert", "/tmp/cert.pem", "--key", "/tmp/key.pem", "--user", "jan", "--pass", "tajne");
            var bus = Sh("XDG_RUNTIME_DIR=/tmp/xdg dbus-daemon --session --fork --print-address=1");
            string[] session = ["-e", "DBUS_SESSION_BUS_ADDRESS=" + bus, "-e", "XDG_RUNTIME_DIR=/tmp/xdg", "-e", "LANG=C.UTF-8"];
            using var cert = X509CertificateLoader.LoadCertificate(System.Text.Encoding.ASCII.GetBytes(Sh("cat /tmp/cert.pem")));
            const string uri = "davs://jan@localhost:8443/";

            // To, co program uruchamia na swoim komputerze, tutaj w kontenerze.
            ProcessStartInfo Command()
            {
                var psi = GioMount.Command(uri);
                var args = psi.ArgumentList.ToList();
                psi.ArgumentList.Clear();
                string[] prefix = ["exec", "-i", .. session, "-e", "LC_ALL=C.UTF-8", "-e", "LANGUAGE=C", name, "/bin/sh"];
                foreach (var a in prefix.Concat(args)) psi.ArgumentList.Add(a);
                psi.FileName = "/usr/bin/podman";
                return psi;
            }

            // Program zabija gio, gdy przerywa rozmowę; zabicie „podman exec” do środka nie sięga.
            void KillGio() => Sh("for p in /proc/[0-9]*; do tr '\\0' ' ' 2>/dev/null < $p/cmdline | grep -q '^gio mount' && kill -9 ${p#/proc/}; done; true");

            var seen = new List<GioQuestion>();
            async Task<GioResult> Mount(int answer, string password = "tajne")
            {
                var result = await GioMount.RunAsync(Command(), password, cert, q =>
                {
                    seen.Add(q);
                    return Task.FromResult(answer);
                }, TimeSpan.FromSeconds(90));
                KillGio();
                return result;
            }

            bool Mounted() => Podman(["exec", .. session, name, "gio", "info", uri]).Code == 0;

            Assert.True(Sh("for i in $(seq 50); do (exec 3<>/dev/tcp/127.0.0.1/8443) 2>/dev/null && echo ok && break; sleep 0.2; done") == "ok");

            // odmowa
            var refused = await Mount(1);
            Assert.True(refused.Cancelled, refused.Error);
            var question = Assert.Single(seen);
            Assert.Equal(GioCertificate.Same, question.Certificate);
            Assert.Equal(2, question.Choices.Count);
            Assert.Contains("localhost", question.Message);
            Assert.False(Mounted());

            // zgoda i złe hasło: komunikat, nic nie podłączone
            var wrong = await Mount(0, "zle");
            Assert.False(wrong.Ok);
            Assert.Equal("Serwer nie przyjął hasła.", wrong.Error);
            Assert.False(Mounted());

            // zamknięte okno (-1) i zamknięte wejście (program zniknął w trakcie pytania): bez zgody
            var closed = await Mount(-1);
            Assert.True(closed.Cancelled, $"ok={closed.Ok} pytań={seen.Count} błąd={closed.Error}");
            using (var p = Process.Start(Command())!)
            {
                var text = "";
                var chunk = new char[4096];
                while (!text.EndsWith("Choice: "))
                {
                    int n = await p.StandardOutput.ReadAsync(chunk, 0, chunk.Length).WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.True(n > 0, text);
                    text += new string(chunk, 0, n);
                }
                p.StandardInput.Close();
                await Task.Delay(TimeSpan.FromSeconds(5));
                Assert.False(Mounted());
                p.Kill(entireProcessTree: true);
            }
            KillGio();

            // zgoda i dobre hasło
            var ok = await Mount(0);
            Assert.True(ok.Ok, ok.Error);
            Assert.True(Mounted());

            // już podłączone: bez pytań; komunikat bywa przetłumaczony, więc program sprawdza „gio info”
            seen.Clear();
            var again = await Mount(0);
            Assert.Empty(seen);
            Assert.True(again.Ok || Mounted(), again.Error);
        }
        finally
        {
            Podman("rm", "-f", "-t", "0", name);
        }
    }
}
