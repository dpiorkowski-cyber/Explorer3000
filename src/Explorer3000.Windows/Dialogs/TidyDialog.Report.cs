using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Raport: pierwsza strona wyniku. Kilka propozycji zamiast setek tysięcy wierszy, przy każdej przycisk do listy tych plików.
/// Sam niczego nie usuwa ani nie zaznacza. Lokalny model może dopisać do propozycji jedno zdanie.
/// </summary>
public sealed partial class TidyDialog
{
    readonly TextBlock _summary = Pieces.Text("", 13);
    readonly HelpMark _basis = new(L.T("Skąd wiadomo, co jest dawno nieużywane"));
    readonly StackPanel _cards = new() { Margin = new Thickness(0, 0, 14, 0) };
    readonly Button _ask = ReportButton(), _modelSettings = ReportButton(), _saveReport = ReportButton();
    readonly Dictionary<TidyGroup, TextBlock> _saidAt = new();
    Dictionary<int, string> _said = new();
    TidyReport? _report;
    CancellationTokenSource? _asking;

    static Button ReportButton() => new() { Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    DockPanel BuildReport()
    {
        _ask.Click += (_, _) => _ = AskModelAsync();
        _ask.Content = L.T("Dopytaj model"); // układ: raz, przy budowie strony
        Steady.Captions(_ask, L.T("Dopytaj model"), L.T("Przerwij"));
        // Znak z systemowej czcionki ikon: SymbolIcon zostaje w takim oknie czarny, jak przy strzałce w FolderPickerDialog.
        var gear = new TextBlock { Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 }; // i18n: bez tłumaczenia
        void GearColor() => gear.SetResourceReference(TextBlock.ForegroundProperty, _modelSettings.IsEnabled ? "TextFillColorPrimaryBrush" : "TextFillColorDisabledBrush"); // i18n: bez tłumaczenia
        GearColor();
        _modelSettings.IsEnabledChanged += (_, _) => GearColor();
        _modelSettings.Content = gear; // układ: raz, przy budowie strony
        _modelSettings.ToolTip = L.T("Ustawienia lokalnego modelu");
        AutomationProperties.SetName(_modelSettings, L.T("Ustawienia lokalnego modelu"));
        _modelSettings.Click += (_, _) => ModelSettings();
        _saveReport.Content = L.T("Zapisz raport…"); // układ: stały napis, nadany raz przy budowie strony
        _saveReport.ToolTip = L.T("Krótki tekst (.md) i obok tabela CSV z listą wszystkich plików. Zostają na tym komputerze.");
        _saveReport.Click += (_, _) => SaveReport();

        var title = Pieces.Text(L.T("Co jest w tym folderze"), 16, bold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _ask, _modelSettings, _saveReport } };
        var top = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        top.Children.Add(title);

        _basis.VerticalAlignment = VerticalAlignment.Top;
        _basis.Margin = new Thickness(12, 0, 0, 0); // układ: raz, przy budowie strony
        var about = new DockPanel { Margin = new Thickness(0, 6, 0, 10) };
        DockPanel.SetDock(_basis, Dock.Right);
        about.Children.Add(_basis);
        about.Children.Add(_summary);

        var page = new DockPanel();
        foreach (var c in new UIElement[] { top, about })
        {
            DockPanel.SetDock(c, Dock.Top);
            page.Children.Add(c);
        }
        page.Children.Add(new ScrollViewer { Content = _cards, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return page;
    }

    /// <summary>Raport z nowego przeglądu. Zdania modelu dotyczyły poprzedniego, więc znikają.</summary>
    void ShowReport(TidyReport report)
    {
        _asking?.Cancel();
        _report = report;
        _said = new();
        // układ: treść zmienia się tylko razem z całą stroną, po nowym przeglądzie
        _summary.Text = report.About;
        _basis.Text = report.Index.Use.Why;
        FillCards();
    }

    void FillCards()
    {
        _cards.Children.Clear(); // układ: karty powstają raz na przegląd i po zmianie ustawień modelu
        _saidAt.Clear();
        if (_report is not { } report || _tree is not { } tree) return;
        if (report.Proposals.Count == 0) _cards.Children.Add(Pieces.Empty(L.T("W tym folderze nie ma już żadnych plików.")));
        for (int i = 0; i < report.Proposals.Count; i++)
        {
            var proposal = report.Proposals[i];
            _cards.Children.Add(ProposalCard(proposal, _said.GetValueOrDefault(i), tree.Groups.FirstOrDefault(g => g.Group == proposal.Group)));
        }
        ShowModelButtons();
    }

    Border ProposalCard(TidyProposal proposal, string? said, TidyGroupLine? group)
    {
        var rows = new StackPanel();
        void Row(TextBlock text)
        {
            text.Margin = new Thickness(0, 0, 0, 4);
            rows.Children.Add(text);
        }
        Row(Pieces.Text(proposal.Title, 15, bold: true));
        Row(Pieces.Text(proposal.Question, 13));
        if (proposal.Details.Length > 0) Row(Pieces.Text(proposal.Details, 13, muted: true));
        if (App.Config.LocalModel.Enabled)
        {
            // Miejsce na zdanie modelu jest od razu, więc jego odpowiedź niczego nie przesuwa.
            var text = Steady.Lines(Pieces.Text(said is null ? "" : L.T($"Model: {said}"), 13), 2);
            text.FontStyle = FontStyles.Italic;
            _saidAt[proposal.Group] = text;
            Row(text);
        }
        var show = new Button { Content = L.T("Pokaż te pliki"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(show, L.T($"Pokaż te pliki: {_report!.Index.Title(proposal.Group)}"));
        show.Click += (_, _) => _groups.SelectedItem = group;
        var decided = Pieces.Line("", 12, muted: true);
        decided.Margin = new Thickness(0, 4, 0, 0);
        decided.TextAlignment = TextAlignment.Center;
        decided.SetBinding(TextBlock.TextProperty, new Binding(nameof(TidyGroupLine.DecidedText)) { Source = group, Mode = BindingMode.OneWay });
        var side = new StackPanel { Width = 160, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { show, decided } };
        var row = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        row.Children.Add(side);
        row.Children.Add(rows);
        var card = Card(row, new Thickness(14, 10, 14, 6));
        card.Margin = new Thickness(0, 0, 0, 10);
        return card;
    }

    // =====================================================================
    // Zdania od modelu
    // =====================================================================

    void ModelSettings()
    {
        if (LocalModelDialog.Edit(this)) FillCards();
    }

    void ShowModelButtons()
    {
        bool enabled = App.Config.LocalModel.Enabled, any = _report?.Proposals.Count > 0;
        _ask.Content = _asking != null ? L.T("Przerwij") : L.T("Dopytaj model");
        Pieces.Enable(_ask, true, ""); // zwykły dymek wraca, zanim dostanie nową treść
        _ask.ToolTip = enabled ? L.T("Lokalny model dopisuje do propozycji jedno zdanie. Dostaje liczby z raportu oraz nazwy największych folderów i plików, nigdy treść.")
            : L.T("Lokalny model może dopisać do propozycji jedno zdanie. Domyślnie wyłączone, najpierw wybierzesz model.");
        var wait = L.T("Poczekaj, aż skończy się wykonywanie planu.");
        Pieces.Enable(_ask, !_busy && any, _busy ? wait : L.T("W tym folderze nie ma już żadnych plików."));
        Pieces.Enable(_modelSettings, _asking == null, L.T("Najpierw przerwij pytanie do modelu."));
        Pieces.Enable(_saveReport, !_busy && any, _busy ? wait : L.T("W tym folderze nie ma już żadnych plików."));
    }

    async Task AskModelAsync()
    {
        if (_asking != null)
        {
            _asking.Cancel();
            return;
        }
        if (_report is not { } report || _busy) return;
        var options = App.Config.LocalModel;
        if (!options.Enabled || options.Model.Length == 0)
        {
            ModelSettings();
            if (!options.Enabled || options.Model.Length == 0) return;
        }
        if (LocalModelServer.At(options.Server) is not { } server)
        {
            _state.Warn(L.T("Ustaw najpierw adres serwera modeli."), (L.T("Ustawienia modelu"), ModelSettings));
            return;
        }

        using var cts = _asking = new CancellationTokenSource();
        ShowModelButtons();
        var model = options.Model;
        try
        {
            // Model zniknął z serwera: nie wczytujemy nic innego za użytkownika.
            if (LocalModelChoice.Warning(model, await server.ListAsync(cts.Token)) is { } warning && new CautionDialog(L.T("Dopytaj model"), warning, L.T("Zapytaj mimo to")) { Owner = this }.ShowDialog() != true) return;
            _state.Info(L.T("Model czyta raport. To może potrwać parę minut, możesz w tym czasie przeglądać listy."));
            var instructions = TidyComments.Instructions(L.Language == L.Polish ? "Polish" : "English");
            var answer = await Task.Run(async () => await server.AskAsync(model, instructions, TidyComments.Question(report), cts.Token));
            if (_closed || _report != report) return;
            _said = new(TidyComments.Read(answer, report));
            for (int i = 0; i < report.Proposals.Count; i++)
                if (_saidAt.TryGetValue(report.Proposals[i].Group, out var text)) text.Text = _said.TryGetValue(i, out var said) ? L.T($"Model: {said}") : "";
            if (_said.Count == 0) _state.Warn(L.T("Model nie napisał niczego, co program może pokazać. Spróbuj innego modelu."), (L.T("Wybierz model…"), ModelSettings));
            else _state.Ok(L.T($"Model dopisał zdania do propozycji: {_said.Count} z {report.Proposals.Count}."));
        }
        catch (OperationCanceledException) { _state.Info(L.T("Pytanie do modelu przerwane")); }
        catch (IOException ex) { ModelFailed(ex.Message); }
        finally
        {
            _asking = null;
            if (!_closed) ShowModelButtons();
        }
    }

    void ModelFailed(string why)
    {
        var text = SystemMessages.Explain(why);
        ErrorLog.WriteShown(text);
        _state.Error(text, (L.T("Spróbuj ponownie"), () => _ = AskModelAsync()), (L.T("Ustawienia modelu"), ModelSettings));
    }

    // =====================================================================
    // Zapis
    // =====================================================================

    void SaveReport()
    {
        if (_report == null || _tree == null) return;
        var dlg = new SaveFileDialog
        {
            Title = L.T("Zapisz raport"),
            FileName = TidyReport.FileName(DateTime.Now),
            Filter = L.T("Pliki Markdown (*.md)|*.md|Wszystkie pliki|*.*"),
        };
        if (dlg.ShowDialog(this) == true) _ = SaveReportAsync(dlg.FileName);
    }

    async Task SaveReportAsync(string path)
    {
        if (_report is not { } report || _tree is not { } tree) return;
        _state.Info(L.T("Zapisuję raport i listę plików…"));
        Pieces.Enable(_saveReport, false, L.T("Raport właśnie się zapisuje."));
        var said = new Dictionary<int, string>(_said);
        try
        {
            await Task.Run(() => TidyReportFile.Save(path, report, tree.Decisions, said, DateTime.Now));
            ReportSaved(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReportNotSaved(ex); }
        finally
        {
            if (!_closed) ShowModelButtons();
        }
    }

    void ReportSaved(string path) => _state.Ok(L.T("Zapisane: raport i obok tabela CSV. Są w nich nazwy i ścieżki Twoich prywatnych plików, więc przejrzyj je, zanim komuś wyślesz."),
        (L.T("Pokaż w folderze"), () => MainWindow.Reveal(path)));

    void ReportNotSaved(Exception ex)
    {
        var text = L.T($"Nie udało się zapisać raportu. Wybierz inny folder. {SystemMessages.Explain(ex.Message)}");
        ErrorLog.WriteShown(text);
        _state.Error(text, (L.T("Spróbuj ponownie"), SaveReport));
    }
}
