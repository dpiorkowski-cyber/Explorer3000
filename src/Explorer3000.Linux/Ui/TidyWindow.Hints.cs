using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Podpowiedzi lokalnego modelu przy wierszach bez decyzji. Przyjęta podpowiedź to zwykła decyzja, reszta nic nie znaczy.</summary>
public sealed partial class TidyWindow
{
    /// <summary>Na jedno kliknięcie: o więcej wierszy naraz użytkownik i tak nie zdecyduje, a model odpowiada powoli.</summary>
    const int MaxAsked = 200;

    readonly Button _suggest = DecisionButton(), _accept = DecisionButton(), _modelSettings = DecisionButton();
    CancellationTokenSource? _asking;

    Control BuildHints()
    {
        _suggest.Click += (_, _) => _ = SuggestAsync();
        _accept.Content = L.T("Przyjmij podpowiedź (4)");
        ToolTip.SetTip(_accept, L.T("Podpowiedź przy zaznaczonych wierszach staje się decyzją"));
        _accept.Click += (_, _) => _ = AcceptAsync();
        _modelSettings.Content = Look.Symbol(Look.Sym.Settings, 14);
        ToolTip.SetTip(_modelSettings, L.T("Ustawienia lokalnego modelu"));
        Avalonia.Automation.AutomationProperties.SetName(_modelSettings, L.T("Ustawienia lokalnego modelu"));
        _modelSettings.Click += async (_, _) =>
        {
            await LocalModelWindow.EditAsync(this);
            ShowHintButtons();
        };
        ShowHintButtons();
        return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { _accept, _suggest, _modelSettings } };
    }

    void ShowHintButtons()
    {
        bool enabled = App.Config.LocalModel.Enabled;
        _suggest.Content = _asking != null ? L.T("Przerwij podpowiedzi") : enabled ? L.T("Podpowiedz") : L.T("Podpowiedzi modelu…");
        ToolTip.SetTip(_suggest, enabled ? L.T("Lokalny model podpowiada, co zrobić z widocznymi wierszami bez decyzji. Dostaje same nazwy, rozmiary i daty.") : null);
        _suggest.IsEnabled = !_busy;
        _modelSettings.IsVisible = enabled;
        _modelSettings.IsEnabled = _asking == null;
        _accept.IsVisible = _tree?.HasHints == true;
        _accept.IsEnabled = !_busy && Selected().Any(l => l.ShownHint != null);
    }

    async Task SuggestAsync()
    {
        if (_asking != null)
        {
            _asking.Cancel();
            return;
        }
        if (_tree is not { } tree || _busy) return;
        if (TidyHints.Needless(tree.Current, _readOnly) is { } needless)
        {
            await Dialogs.Info(this, L.T("Podpowiedzi lokalnego modelu"), needless);
            return;
        }
        var options = App.Config.LocalModel;
        if (!options.Enabled || options.Model.Length == 0)
        {
            if (!await LocalModelWindow.EditAsync(this) || !options.Enabled || options.Model.Length == 0)
            {
                ShowHintButtons();
                return;
            }
        }
        if (LocalModelServer.At(options.Server) is not { } server)
        {
            await Dialogs.Info(this, L.T("Podpowiedzi lokalnego modelu"), L.T("Ustaw najpierw adres serwera modeli."));
            return;
        }
        var lines = tree.Undecided(Selected(), MaxAsked);
        if (lines.Count == 0)
        {
            _state.Text = L.T("Wszystkie widoczne wiersze mają już decyzję albo podpowiedź. Rozwiń folder, żeby zapytać o jego zawartość.");
            return;
        }

        using var cts = _asking = new CancellationTokenSource();
        ShowHintButtons();
        var (places, source, readOnly, model) = (_places.ToList(), _source, _readOnly, options.Model);
        int asked = 0, hinted = 0;
        try
        {
            // Model zniknął z serwera: nie wczytujemy nic innego za użytkownika.
            if (LocalModelChoice.Warning(model, await server.ListAsync(cts.Token)) is { } warning && !await Dialogs.Confirm(this, L.T("Podpowiedzi lokalnego modelu"), warning, L.T("Zapytaj mimo to"), L.T("Anuluj"))) return;
            var targets = await Task.Run(() => TidyHints.Targets(tree.Decisions.Targets(), places, source));
            // „Usuń” w folderze tylko do odczytu nie ma sensu.
            var instructions = TidyHints.Instructions(lines[0].Row.Group, !readOnly, L.Language == L.Polish ? "Polish" : "English");
            foreach (var batch in lines.Chunk(TidyHints.BatchSize))
            {
                _state.Text = L.T($"Model podpowiada: {asked:N0} z {lines.Count:N0}…");
                var answer = await Task.Run(async () =>
                {
                    var question = TidyHints.Question(tree.Index, batch.Select(l => l.Row).ToList(), targets);
                    return await server.AskAsync(model, instructions, question, cts.Token);
                });
                if (_closed || _tree != tree) return;
                foreach (var (i, hint) in TidyHints.Read(answer, batch.Length, targets, !readOnly))
                {
                    tree.SetHint(batch[i], hint);
                    hinted++;
                }
                asked += batch.Length;
                ShowHintButtons();
            }
            _state.Text = hinted == 0 ? L.T("Model nie dał żadnej podpowiedzi, którą program rozumie. Spróbuj innego modelu.") : L.T($"Podpowiedzi: {hinted:N0} z {lines.Count:N0}. Klawisz 4 przyjmuje podpowiedź.");
        }
        catch (OperationCanceledException) { _state.Text = L.T("Podpowiedzi przerwane"); }
        catch (IOException ex)
        {
            _state.Text = "";
            if (!_closed) await Dialogs.Info(this, L.T("Podpowiedzi lokalnego modelu"), ex.Message);
        }
        finally
        {
            _asking = null;
            if (!_closed) ShowHintButtons();
        }
    }

    /// <summary>Każdy zaznaczony wiersz dostaje swoją podpowiedź jako decyzję. Bez wskazanego folderu przenoszenie pyta o niego.</summary>
    async Task AcceptAsync(bool advance = false)
    {
        if (_tree == null || _busy) return;
        var lines = Selected().Where(l => l.ShownHint != null).ToList();
        if (lines.Count == 0) return;
        foreach (var same in lines.GroupBy(l => (l.ShownHint!.Action, l.ShownHint.Target)).ToList())
        {
            var (action, target) = same.Key;
            if (action == TidyAction.Move && target == null)
            {
                if (_target == null && !await PickTargetAsync()) continue;
                target = _target;
            }
            Decide(new TidyDecision(action, target), same.ToList());
        }
        ShowHintButtons();
        if (advance) Advance();
    }
}
