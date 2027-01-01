using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>„Loguj się kluczem”: w każdej chwili jest jeden następny krok, a ponowienie nieudanych nie gubi udanych.</summary>
public class SshKeyStepsTests
{
    const string Key = "/home/jan/.ssh/id_dom";
    static readonly SshKeys.PublicKey Public = new("ssh-ed25519", [1], "jan");

    static HostEntry Host(string name, RemoteAuth auth, string? key = null) => new()
    {
        Name = name, Address = "192.168.1.10", User = "jan",
        Methods = { new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "192.168.1.10", User = "jan", Port = 22, Auth = auth, KeyPath = key } } },
    };

    static string Names(List<SshKeyTarget> targets) => string.Join(",", targets.Select(t => t.Host.Name));

    static void Run(SshKeySteps steps, List<SshKeyTarget> targets, params SshKeyInstallState[] states)
    {
        var batch = new SshKeyBatch(targets, Public);
        for (int i = 0; i < states.Length; i++) batch.Items[i].State = states[i];
        steps.Start(batch);
    }

    [Fact]
    public void Next_step_goes_from_upload_to_switch_and_back_to_failed()
    {
        var db = new HostsDatabase { Hosts = { Host("a", RemoteAuth.Password), Host("b", RemoteAuth.Auto), Host("c", RemoteAuth.Password), Host("d", RemoteAuth.Key, Key) } };
        var steps = new SshKeySteps(new SshKeyPicker(db), Key);
        Assert.Empty(steps.ToUpload);
        Assert.Empty(steps.ToSwitch);
        foreach (var h in db.Hosts) steps.Picker.Set(h.Id, true);
        Assert.Equal("a,b,c,d", Names(steps.ToUpload));
        Assert.Equal("a,b,c", Names(steps.NotUsing));

        Run(steps, steps.ToUpload, SshKeyInstallState.Added, SshKeyInstallState.AlreadyPresent, SshKeyInstallState.Failed, SshKeyInstallState.AlreadyPresent);
        Assert.Empty(steps.ToUpload);
        Assert.Equal("a,b", Names(steps.ToSwitch)); // d loguje się tym kluczem od dawna
        Assert.Equal("c", Names(steps.Failed));

        Run(steps, steps.Failed, SshKeyInstallState.Added); // ponowienie nie gubi poprzednich
        Assert.Equal("a,b,c", Names(steps.ToSwitch));
        Run(steps, [steps.Picker.TargetOf(db.Hosts[2].Id)!], SshKeyInstallState.Failed);

        var r = SshKeyBatch.SwitchToKey(db, steps.ToSwitch, Key);
        steps.Reload(db);
        Assert.Equal(2, r.Changed.Count);
        Assert.Empty(steps.ToSwitch);
        Assert.Equal("c", Names(steps.ToUpload)); // zostało to, co się nie udało
        Assert.Equal("klucz id_dom", steps.Picker.TargetOf(db.Hosts[1].Id)!.Login);
    }

    [Fact]
    public void Newly_checked_server_brings_back_step_one()
    {
        var db = new HostsDatabase { Hosts = { Host("a", RemoteAuth.Password), Host("b", RemoteAuth.Password) } };
        var steps = new SshKeySteps(new SshKeyPicker(db), Key);
        steps.Picker.Set(db.Hosts[0].Id, true);
        Run(steps, steps.ToUpload, SshKeyInstallState.Added);
        Assert.StartsWith("Krok 2", steps.Hint(false));
        steps.Picker.Set(db.Hosts[1].Id, true);
        Assert.Equal("b", Names(steps.ToUpload));
        Assert.Empty(steps.ToSwitch);
        Assert.StartsWith("Krok 1", steps.Hint(false));
    }

    /// <summary>Domyślne logowanie nowych połączeń: przełączenie musi coś zmienić, ale hasło zostaje w zapasie.</summary>
    [Fact]
    public void Automatic_login_tries_the_chosen_key_first_and_keeps_the_password()
    {
        var db = new HostsDatabase { Hosts = { Host("a", RemoteAuth.Auto) } };
        var c = db.Hosts[0].Methods[0].Connection!;
        Assert.Equal("automatycznie", SshKeyTarget.For(db.Hosts[0])!.Login);
        var r = SshKeyBatch.SwitchToKey(db, [SshKeyTarget.For(db.Hosts[0])!], Key);
        Assert.Equal((RemoteAuth.Auto, Key, Key), (c.Auth, c.KeyPath, db.Hosts[0].KeyPath));
        Assert.Same(c, Assert.Single(r.Changed));
        Assert.Empty(r.SecretTargets);
    }

    [Fact]
    public void Summary_and_captions_say_how_many()
    {
        var db = new HostsDatabase { Hosts = { Host("a", RemoteAuth.Password), Host("b", RemoteAuth.Password), Host("c", RemoteAuth.Password) } };
        var batch = new SshKeyBatch(db.Hosts.Select(h => SshKeyTarget.For(h)!), Public);
        foreach (var i in batch.Items) i.State = SshKeyInstallState.Added;
        Assert.Equal(("Klucz jest na 3 z 3 serwerów.", true), SshKeySteps.Summary(batch.Items));
        (batch.Items[1].State, batch.Items[2].State) = (SshKeyInstallState.Failed, SshKeyInstallState.Cancelled);
        var (text, ok) = SshKeySteps.Summary(batch.Items);
        Assert.False(ok);
        Assert.StartsWith("Klucz jest na 1 z 3 serwerów. Błędy: 1. Pominięte: 1.", text);
        Assert.Equal("Wgraj klucz na 1 serwer", SshKeySteps.UploadText(1));
        Assert.Equal("Przełącz 3 serwery na klucz", SshKeySteps.SwitchText(3));
        Assert.Equal("Przełącz 12 serwerów na klucz", SshKeySteps.SwitchText(12));
    }
}
