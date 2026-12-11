using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Hasła połączeń w Secret Service (GNOME Keyring / KWallet) przez <c>secret-tool</c> (pakiet libsecret-tools).
/// Sekret idzie przez standardowe wejście, nigdy w argumentach (te widać w liście procesów).
/// Bez secret-tool hasła nie są zapamiętywane - program pyta przy każdym połączeniu.
/// </summary>
public sealed class SecretToolStore : ISecretStore
{
    const string Attr = "explorer3000-target";

    public static bool Available => Desktop.Which("secret-tool") != null;

    static (int Code, string Out) Run(string? stdin, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin != null,
                UseShellExecute = false,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "");
            if (stdin != null)
            {
                p.StandardInput.Write(stdin);
                p.StandardInput.Close();
            }
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return (p.ExitCode, output);
        }
        catch
        {
            return (-1, "");
        }
    }

    public string? Get(string target)
    {
        if (!Available) return null;
        var (code, output) = Run(null, "lookup", Attr, target);
        return code == 0 ? output : null;
    }

    public void Set(string target, string user, string secret)
    {
        if (!Available) throw new InvalidOperationException("Brak secret-tool (sudo apt install libsecret-tools) - hasło nie zostało zapamiętane.");
        var (code, _) = Run(secret, "store", "--label=Explorer3000: " + target, Attr, target, "user", user);
        if (code != 0) throw new InvalidOperationException("Nie udało się zapisać hasła w magazynie haseł (secret-tool).");
    }

    public void Delete(string target)
    {
        if (Available) Run(null, "clear", Attr, target);
    }
}
