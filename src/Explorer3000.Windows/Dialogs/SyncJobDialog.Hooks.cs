using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Polecenia przed i po przebiegu (D35) w oknie zadania - zwijana sekcja jak „Filtry”.</summary>
public sealed partial class SyncJobDialog
{
    sealed record HookBoxes(TextBox Program, TextBox Arguments, TextBox Timeout);

    readonly Expander _hooksExp = new();
    readonly TextBlock _hooksSummary = Steady.Line(Label("", secondary: true, size: 13));
    HookBoxes? _before, _after;

    void AddHooksSection(StackPanel body, SyncJob src)
    {
        var panel = new StackPanel();
        var help = Label(L.T("Program albo skrypt uruchamiany przed każdym przebiegiem (także z harmonogramu) i po nim, np. zatrzymanie usługi przed kopią. Argumenty rozdziela się spacjami, a te ze spacją bierze w cudzysłów. Gdy polecenie „przed” się nie uda, przebieg nie rusza. Polecenie „po” uruchamia się zawsze, gdy „przed” się udało."), secondary: true, size: 12);
        help.ToolTip = L.T("Polecenie „po” dostaje wynik w zmiennej E3K_RESULT (ok, errors, held, cancelled), a nazwę zadania w E3K_JOB. Powłoka i zmienne w argumentach nie działają.");
        panel.Children.Add(help);
        _before = AddHookRows(panel, L.T("Przed:"), src.Before);
        _after = AddHookRows(panel, L.T("Po:"), src.After);
        body.Children.Add(Section(_hooksExp, L.T("Polecenia przed i po"), _hooksSummary, panel));
        _before.Program.TextChanged += (_, _) => UpdateHooksSummary();
        _after.Program.TextChanged += (_, _) => UpdateHooksSummary();
        UpdateHooksSummary();
    }

    static HookBoxes AddHookRows(StackPanel panel, string label, SyncHook? hook)
    {
        var program = new TextBox { Text = hook?.Program ?? "", ToolTip = L.T("program albo skrypt, np. C:\\Windows\\System32\\net.exe") };
        var args = new TextBox { Text = hook?.Arguments ?? "", Margin = new Thickness(0, 6, 0, 0), ToolTip = L.T("argumenty, np. stop MojaUsługa") };
        var timeout = new TextBox { Text = (hook?.TimeoutMinutes ?? SyncHook.DefaultTimeoutMinutes).ToString(), Width = 60 };
        var head = Label(label, size: 13);
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(0, 10, 0, 4);
        panel.Children.Add(head);
        var browse = new Button { Content = "…", Margin = new Thickness(6, 0, 0, 0), MinWidth = 36, ToolTip = L.T("Wybierz plik") };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = L.T("Programy|*.exe;*.cmd;*.bat|Wszystkie pliki|*.*"), Title = L.T("Wybierz program albo skrypt") };
            if (dlg.ShowDialog() == true) program.Text = dlg.FileName;
        };
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(program);
        panel.Children.Add(row);
        panel.Children.Add(args);
        var tRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var tLabel = Label(L.T("Limit czasu:"), size: 13);
        tLabel.VerticalAlignment = VerticalAlignment.Center;
        tLabel.Margin = new Thickness(0, 0, 8, 0);
        var tUnit = Label(L.T("min"), secondary: true, size: 13);
        tUnit.VerticalAlignment = VerticalAlignment.Center;
        tUnit.Margin = new Thickness(8, 0, 0, 0);
        tRow.Children.Add(tLabel);
        tRow.Children.Add(timeout);
        tRow.Children.Add(tUnit);
        panel.Children.Add(tRow);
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
    static (SyncHook? Hook, string? Error) ReadHook(HookBoxes? boxes, string which)
    {
        if (boxes == null || string.IsNullOrWhiteSpace(boxes.Program.Text)) return (null, null);
        if (!int.TryParse(boxes.Timeout.Text.Trim(), out var minutes)) minutes = -1;
        var hook = new SyncHook { Program = boxes.Program.Text.Trim(), Arguments = boxes.Arguments.Text.Trim(), TimeoutMinutes = minutes };
        return SyncHooks.Validate(hook) is { } error ? (null, $"{which}: {error}") : (hook, null);
    }
}
