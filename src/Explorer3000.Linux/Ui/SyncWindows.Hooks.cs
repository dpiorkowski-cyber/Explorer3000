using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>Polecenia przed i po przebiegu (D35) w oknie zadania - zwijana sekcja jak „Filtry”.</summary>
public sealed partial class SyncJobWindow
{
    sealed record HookBoxes(TextBox Program, TextBox Arguments, TextBox Timeout);

    readonly Expander _hooksExp = new();
    readonly TextBlock _hooksSummary = Steady.Line(Look.Text("", 13, muted: true));
    HookBoxes? _before, _after;

    void AddHooksSection(SyncJob src)
    {
        var panel = new StackPanel { Spacing = 6 };
        var help = Look.Text(L.T("Program albo skrypt uruchamiany przed każdym przebiegiem (także z harmonogramu) i po nim, np. zatrzymanie usługi przed kopią. Argumenty rozdziela się spacjami, a te ze spacją bierze w cudzysłów. Gdy polecenie „przed” się nie uda, przebieg nie rusza. Polecenie „po” uruchamia się zawsze, gdy „przed” się udało."), 12, muted: true);
        help.TextWrapping = TextWrapping.Wrap;
        ToolTip.SetTip(help, L.T("Polecenie „po” dostaje wynik w zmiennej E3K_RESULT (ok, errors, held, cancelled), a nazwę zadania w E3K_JOB. Powłoka i zmienne w argumentach nie działają."));
        panel.Children.Add(help);
        _before = AddHookRows(panel, L.T("Przed:"), src.Before);
        _after = AddHookRows(panel, L.T("Po:"), src.After);
        Body.Children.Add(Section(_hooksExp, L.T("Polecenia przed i po"), _hooksSummary, panel));
        foreach (var b in new[] { _before, _after })
            b.Program.TextChanged += (_, _) => UpdateHooksSummary();
        UpdateHooksSummary();
    }

    HookBoxes AddHookRows(StackPanel panel, string label, SyncHook? hook)
    {
        var program = new TextBox { Text = hook?.Program ?? "", PlaceholderText = L.T("program albo skrypt, np. /usr/bin/systemctl") };
        var args = new TextBox { Text = hook?.Arguments ?? "", PlaceholderText = L.T("argumenty, np. --user stop moja-usługa") };
        var timeout = new TextBox { Text = (hook?.TimeoutMinutes ?? SyncHook.DefaultTimeoutMinutes).ToString(), Width = 60 };
        var head = Look.Text(label, 13, bold: true);
        head.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(head);
        var browse = Look.Button("…", async () =>
        {
            var files = await StorageProvider.OpenAsync(new FilePickerOpenOptions { Title = L.T("Wybierz program albo skrypt") });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) program.Text = p;
        }, L.T("Wybierz plik"));
        browse.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(program);
        panel.Children.Add(row);
        panel.Children.Add(args);
        var tLabel = Look.Text(L.T("Limit czasu:"), 13);
        tLabel.VerticalAlignment = VerticalAlignment.Center;
        var tUnit = Look.Text(L.T("min"), 13, muted: true);
        tUnit.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { tLabel, timeout, tUnit } });
        return new HookBoxes(program, args, timeout);
    }

    void UpdateHooksSummary()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_before?.Program.Text)) parts.Add(L.T("przed"));
        if (!string.IsNullOrWhiteSpace(_after?.Program.Text)) parts.Add(L.T("po"));
        _hooksSummary.Text = parts.Count == 0 ? L.T("brak") : string.Join(", ", parts);
    }

    /// <summary>Polecenie z pól (null = puste) albo błąd do pokazania.</summary>
    (SyncHook? Hook, string? Error) ReadHook(HookBoxes? boxes, string which)
    {
        if (boxes == null || string.IsNullOrWhiteSpace(boxes.Program.Text)) return (null, null);
        if (!int.TryParse((boxes.Timeout.Text ?? "").Trim(), out var minutes)) minutes = -1;
        var hook = new SyncHook { Program = boxes.Program.Text!.Trim(), Arguments = (boxes.Arguments.Text ?? "").Trim(), TimeoutMinutes = minutes };
        return SyncHooks.Validate(hook) is { } error ? (null, $"{which}: {error}") : (hook, null);
    }
}
