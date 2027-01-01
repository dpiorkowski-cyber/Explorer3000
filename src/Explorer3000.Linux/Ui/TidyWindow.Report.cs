using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Raport: pierwsza strona wyniku. Kilka propozycji zamiast setek tysięcy wierszy, przy każdej przycisk do listy tych plików.
/// Sam niczego nie usuwa ani nie zaznacza. Lokalny model może dopisać do propozycji jedno zdanie.
/// </summary>
public sealed partial class TidyWindow
{
    readonly TextBlock _summary = Look.Text("", 13);
    readonly HelpMark _basis = new(L.T("Skąd wiadomo, co jest dawno nieużywane"));
    readonly StackPanel _cards = new() { Spacing = 10, Margin = new Thickness(0, 0, 14, 0) };
    readonly ScrollViewer _cardsView = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Button _ask = new() { VerticalAlignment = VerticalAlignment.Center }, _modelSettings = new() { VerticalAlignment = VerticalAlignment.Center }, _saveReport = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Dictionary<TidyGroup, TextBlock> _saidAt = new();
    Dictionary<int, string> _said = new();
    TidyReport? _report;
    CancellationTokenSource? _asking;

    Control BuildReport()
    {
        _ask.Click += (_, _) => _ = AskModelAsync();
        _ask.Content = L.T("Dopytaj model"); // układ: raz, przy budowaniu okna
        Steady.Captions(_ask, L.T("Dopytaj model"), L.T("Przerwij"));
        _modelSettings.Content = Look.Symbol(Look.Sym.Settings, 14); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_modelSettings, L.T("Ustawienia lokalnego modelu"));
        Avalonia.Automation.AutomationProperties.SetName(_modelSettings, L.T("Ustawienia lokalnego modelu"));
        _modelSettings.Click += (_, _) => _ = ModelSettingsAsync();
        _saveReport.Content = L.T("Zapisz raport…"); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_saveReport, L.T("Krótki tekst (.md) i obok tabela CSV z listą wszystkich plików. Zostają na tym komputerze."));
        _saveReport.Click += (_, _) => _ = SaveReportAsync();

        var title = Look.Text(L.T("Co jest w tym folderze"), 16, bold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _ask, _modelSettings, _saveReport } };
        var top = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        top.Children.Add(title);

        _basis.VerticalAlignment = VerticalAlignment.Top;
        _basis.Margin = new Thickness(12, 0, 0, 0); // układ: raz, przy budowaniu okna
        var about = new DockPanel { Margin = new Thickness(0, 6, 0, 10) };
        DockPanel.SetDock(_basis, Dock.Right);
        about.Children.Add(_basis);
        about.Children.Add(_summary);

        _cardsView.Content = _cards; // układ: raz, przy budowaniu okna
        var page = new DockPanel();
        foreach (var c in new Control[] { top, about })
        {
            DockPanel.SetDock(c, Dock.Top);
            page.Children.Add(c);
        }
        page.Children.Add(_cardsView);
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
            _cards.Children.Add(Card(proposal, _said.GetValueOrDefault(i), tree.Groups.FirstOrDefault(g => g.Group == proposal.Group)));
        }
        ShowModelButtons();
    }

    Control Card(TidyProposal proposal, string? said, TidyGroupLine? group)
    {
        var rows = new StackPanel { Spacing = 4 };
        rows.Children.Add(Look.Text(proposal.Title, 15, bold: true));
        rows.Children.Add(Look.Text(proposal.Question, 13));
        if (proposal.Details.Length > 0) rows.Children.Add(Look.Text(proposal.Details, 13, muted: true));
        if (App.Config.LocalModel.Enabled)
        {
            // Miejsce na zdanie modelu jest od razu, więc jego odpowiedź niczego nie przesuwa.
            var text = Steady.Lines(Look.Text(said is null ? "" : L.T($"Model: {said}"), 13), 2);
            text.FontStyle = FontStyle.Italic;
            _saidAt[proposal.Group] = text;
            rows.Children.Add(text);
        }
        var show = new Button { Content = L.T("Pokaż te pliki"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(show, L.T($"Pokaż te pliki: {_report!.Index.Title(proposal.Group)}"));
        show.Click += (_, _) => _groups.SelectedItem = group;
        var decided = Steady.Line(Look.Text("", 12, muted: true));
        decided.TextAlignment = TextAlignment.Center;
        decided.DataContext = group;
        decided.Bind(TextBlock.TextProperty, new Binding(nameof(TidyGroupLine.DecidedText)) { Mode = BindingMode.OneWay });
        var side = new StackPanel { Width = 160, Spacing = 4, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { show, decided } };
        var row = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        row.Children.Add(side);
        row.Children.Add(rows);
        return new Border { Child = row, Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(6), Background = Look.Card, BorderBrush = Look.Stroke, BorderThickness = new Thickness(1) };
    }

    // =====================================================================
    // Zdania od modelu
    // =====================================================================

    async Task ModelSettingsAsync()
    {
        if (await LocalModelWindow.EditAsync(this) && !_closed) FillCards();
    }

    void ShowModelButtons()
    {
        bool enabled = App.Config.LocalModel.Enabled, any = _report?.Proposals.Count > 0;
        _ask.Content = _asking != null ? L.T("Przerwij") : L.T("Dopytaj model");
        ToolTip.SetTip(_ask, enabled ? L.T("Lokalny model dopisuje do propozycji jedno zdanie. Dostaje liczby z raportu oraz nazwy największych folderów i plików, nigdy treść.")
            : L.T("Lokalny model może dopisać do propozycji jedno zdanie. Domyślnie wyłączone, najpierw wybierzesz model."));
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
            await ModelSettingsAsync();
            if (_closed || !options.Enabled || options.Model.Length == 0) return;
        }
        if (LocalModelServer.At(options.Server) is not { } server)
        {
            _state.Warn(L.T("Ustaw najpierw adres serwera modeli."), (L.T("Ustawienia modelu"), () => _ = ModelSettingsAsync()));
            return;
        }

        using var cts = _asking = new CancellationTokenSource();
        ShowModelButtons();
        var model = options.Model;
        try
        {
            // Model zniknął z serwera: nie wczytujemy nic innego za użytkownika.
            if (LocalModelChoice.Warning(model, await server.ListAsync(cts.Token)) is { } warning && !await Dialogs.Confirm(this, L.T("Dopytaj model"), warning, L.T("Zapytaj mimo to"), L.T("Anuluj"))) return;
            _state.Info(L.T("Model czyta raport. To może potrwać parę minut, możesz w tym czasie przeglądać listy."));
            var instructions = TidyComments.Instructions(L.Language == L.Polish ? "Polish" : "English");
            var answer = await Task.Run(async () => await server.AskAsync(model, instructions, TidyComments.Question(report), cts.Token));
            if (_closed || _report != report) return;
            _said = new(TidyComments.Read(answer, report));
            for (int i = 0; i < report.Proposals.Count; i++)
                if (_saidAt.TryGetValue(report.Proposals[i].Group, out var text)) text.Text = _said.TryGetValue(i, out var said) ? L.T($"Model: {said}") : "";
            if (_said.Count == 0) _state.Warn(L.T("Model nie napisał niczego, co program może pokazać. Spróbuj innego modelu."), (L.T("Wybierz model…"), () => _ = ModelSettingsAsync()));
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
        _state.Error(text, (L.T("Spróbuj ponownie"), () => _ = AskModelAsync()), (L.T("Ustawienia modelu"), () => _ = ModelSettingsAsync()));
    }

    // =====================================================================
    // Zapis
    // =====================================================================

    async Task SaveReportAsync()
    {
        if (_report is not { } report || _tree is not { } tree) return;
        var file = await StorageProvider.SaveAsync(new FilePickerSaveOptions
        {
            Title = L.T("Zapisz raport"),
            SuggestedFileName = TidyReport.FileName(DateTime.Now),
            DefaultExtension = "md",
            FileTypeChoices = [new FilePickerFileType(L.T("Pliki Markdown")) { Patterns = ["*.md"] }],
        });
        if (file?.TryGetLocalPath() is not { } path || _closed) return;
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
        _state.Error(text, (L.T("Spróbuj ponownie"), () => _ = SaveReportAsync()));
    }
}
