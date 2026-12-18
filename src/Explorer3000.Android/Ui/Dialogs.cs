using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Okna dialogowe na telefonie: warstwa nad widokiem (Android nie ma osobnych okien). Systemowe „Wstecz” i dotknięcie
/// tła zamykają okno jak „Anuluj” (poza oknem postępu - to ma własny „Przerwij”). Wszystkie metody w wątku UI.
/// </summary>
public static class Dialogs
{
    sealed record Open(Action<int> Close, bool Cancelable);

    static Panel? _host;
    static readonly Stack<Open> Stack = new();

    /// <summary>Warstwa, w której pojawiają się okna (ustawia MainView).</summary>
    public static void Attach(Panel host)
    {
        _host = host;
        // Pole z fokusem (np. hasło na dole formularza) przewijane do widoku, gdy klawiatura zmniejszy warstwę.
        host.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.Source is Control c) Dispatcher.UIThread.Post(() => c.BringIntoView(), DispatcherPriority.Background);
        });
    }

    /// <summary>
    /// Wysokość klawiatury ekranowej (dp) - warstwa okien kończy się nad nią, żeby okno i jego przyciski były widoczne
    /// (Avalonia na Androidzie nie zmniejsza widoku pod klawiaturę). Ustawia MainView.
    /// </summary>
    public static void SetKeyboardHeight(double height)
    {
        if (_host == null) return;
        _host.Margin = new Thickness(0, 0, 0, Math.Max(0, height));
        if (TopLevel.GetTopLevel(_host)?.FocusManager?.GetFocusedElement() is Control c)
            Dispatcher.UIThread.Post(() => c.BringIntoView(), DispatcherPriority.Background);
    }

    public static bool IsOpen => Stack.Count > 0;

    /// <summary>Systemowe Wstecz: zamyka wierzchnie okno jak „Anuluj”. False - nie było okna (Wstecz idzie dalej).</summary>
    public static bool CancelTop()
    {
        if (Stack.Count == 0) return false;
        var top = Stack.Peek();
        if (top.Cancelable) top.Close(-1);
        return true;
    }

    public sealed record Choice(string Text, bool Accent = false);

    /// <summary>
    /// Okno z tytułem, treścią i przyciskami (pierwszy zwykle „Anuluj”, ostatni - główny). Wynik: indeks przycisku,
    /// -1 = anulowano (Wstecz, tło). <paramref name="validate"/> przed zamknięciem przyciskiem o indeksie &gt; 0:
    /// komunikat błędu (okno zostaje) albo null.
    /// </summary>
    public static Task<int> ShowAsync(string title, Control? body, IReadOnlyList<Choice> buttons, Func<int, string?>? validate = null,
        bool cancelable = true) => Show(title, body, buttons, validate, cancelable, out _);

    /// <summary>
    /// Jak <see cref="ShowAsync(string, Control?, IReadOnlyList{Choice}, Func{int, string?}?, bool)"/>, ale okno da się
    /// zamknąć z kodu: <paramref name="close"/>(wynik) - np. gdy treść się zdezaktualizowała i trzeba ją pokazać od nowa.
    /// </summary>
    public static Task<int> ShowAsync(string title, Control? body, IReadOnlyList<Choice> buttons, out Action<int> close) =>
        Show(title, body, buttons, null, true, out close);

    static Task<int> Show(string title, Control? body, IReadOnlyList<Choice> buttons, Func<int, string?>? validate,
        bool cancelable, out Action<int> close)
    {
        var tcs = new TaskCompletionSource<int>();
        close = _ => { };
        if (_host == null)
        {
            tcs.SetResult(-1);
            return tcs.Task;
        }
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Grid layer = new();
        Open? entry = null;

        void Close(int result)
        {
            if (entry == null) return;
            _host!.Children.Remove(layer);
            // Zdejmij ten wpis (zwykle wierzchni).
            var rest = Stack.Where(o => !ReferenceEquals(o, entry)).Reverse().ToList();
            Stack.Clear();
            foreach (var o in rest) Stack.Push(o);
            entry = null;
            tcs.TrySetResult(result);
        }

        void Press(int index)
        {
            if (validate != null && index > 0 && validate(index) is { } msg)
            {
                error.Text = msg;
                error.IsVisible = true;
                return;
            }
            Close(index);
        }

        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        int accent = -1;
        for (int i = 0; i < buttons.Count; i++)
        {
            int index = i;
            var b = new Button
            {
                Content = buttons[i].Text,
                Padding = new Thickness(14, 8),
                Margin = new Thickness(8, 4, 0, 0),
                MinWidth = 72,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            if (buttons[i].Accent)
            {
                b.Classes.Add("accent");
                accent = index;
            }
            b.Click += (_, _) => Press(index);
            row.Children.Add(b);
        }
        // Enter (klawisz „gotowe” klawiatury) w polu tekstowym: w ostatnim polu - główny przycisk, wcześniej - następne pole.
        layer.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.Source is not TextBox { AcceptsReturn: false } box) return;
            e.Handled = true;
            var boxes = layer.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.IsEnabled).ToList();
            int at = boxes.IndexOf(box);
            if (at >= 0 && at < boxes.Count - 1) boxes[at + 1].Focus(NavigationMethod.Tab);
            else if (accent >= 0) Press(accent);
        };

        var content = new StackPanel { Spacing = 14 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (body != null) content.Children.Add(body);
        content.Children.Add(error);
        content.Children.Add(row);

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            Margin = new Thickness(20),
            MaxWidth = 480,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new ScrollViewer { Content = content },
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        card.PointerPressed += (_, e) => e.Handled = true; // dotknięcie okna nie działa jak dotknięcie tła

        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)) };
        if (cancelable) dim.PointerPressed += (_, _) => Close(-1);
        layer.Children.Add(dim);
        layer.Children.Add(card);
        _host.Children.Add(layer);
        entry = new Open(Close, cancelable);
        Stack.Push(entry);
        close = Close;
        return tcs.Task;
    }

    public static async Task<bool> ConfirmAsync(string title, string text, string ok, bool accent = true) =>
        await ShowAsync(title, Text(text), new[] { new Choice(L.T("Anuluj")), new Choice(ok, accent) }) == 1;

    public static Task MessageAsync(string title, string text) =>
        ShowAsync(title, Text(text), new[] { new Choice(L.T("OK"), true) });

    /// <summary>Pole tekstowe; null = anulowano. <paramref name="validate"/>: komunikat błędu albo null.</summary>
    public static async Task<string?> PromptAsync(string title, string? label, string initial, string ok,
        Func<string, string?>? validate = null, int selectLength = -1)
    {
        var box = new TextBox { Text = initial };
        FocusOnShow(box, selectLength < 0 ? initial.Length : selectLength);
        var body = new StackPanel { Spacing = 8 };
        if (label != null) body.Children.Add(Text(label));
        body.Children.Add(box);
        int r = await ShowAsync(title, body, new[] { new Choice(L.T("Anuluj")), new Choice(ok, true) },
            _ => validate?.Invoke(box.Text ?? ""));
        return r == 1 ? box.Text ?? "" : null;
    }

    /// <summary>Lista możliwości (menu); wynik: indeks albo -1.</summary>
    public static async Task<int> ChooseAsync(string title, IReadOnlyList<string> options)
    {
        int chosen = -1;
        Action<int> close = _ => { };
        var list = new StackPanel { Spacing = 2 };
        for (int i = 0; i < options.Count; i++)
        {
            int index = i;
            var b = new Button
            {
                // TextBlock, nie napis: w napisie przycisku „_” to znacznik klawisza skrótu (znika z „Dysk_SMB”).
                Content = new TextBlock { Text = options[i], TextWrapping = TextWrapping.Wrap },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12),
                Background = Brushes.Transparent,
            };
            b.Click += (_, _) =>
            {
                chosen = index;
                close(-1);
            };
            list.Children.Add(b);
        }
        var task = Show(title, list, new[] { new Choice(L.T("Anuluj")) }, null, true, out close);
        await task;
        return chosen;
    }

    /// <summary>Okno postępu z przyciskiem „Przerwij” (przerywa <paramref name="cts"/>); zamyka je <see cref="Progress.Close"/>.</summary>
    public static Progress ShowProgress(string title, CancellationTokenSource cts)
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, IsIndeterminate = true, Height = 6 };
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12 };
        var task = Show(title, new StackPanel { Spacing = 10, Children = { bar, text } },
            new[] { new Choice(L.T("Przerwij")) }, null, cancelable: false, out var close);
        var p = new Progress(bar, text, close);
        task.ContinueWith(t => { if (t.Result == 0) cts.Cancel(); }, TaskScheduler.FromCurrentSynchronizationContext());
        return p;
    }

    public sealed class Progress(ProgressBar bar, TextBlock text, Action<int> close)
    {
        /// <summary>Postęp 0-1 (null - nieokreślony) i opis. Z dowolnego wątku.</summary>
        public void Report(double? fraction, string description) => Dispatcher.UIThread.Post(() =>
        {
            bar.IsIndeterminate = fraction == null;
            if (fraction is double f) bar.Value = Math.Clamp(f, 0, 1);
            text.Text = description;
        });

        public void Close() => close(-1);
    }

    public static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>Fokus (i klawiatura ekranowa) na polu po pokazaniu okna; zaznaczone pierwsze <paramref name="selectLength"/> znaków.</summary>
    public static void FocusOnShow(TextBox box, int selectLength)
    {
        box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus(NavigationMethod.Tab);
            box.SelectionStart = 0;
            box.SelectionEnd = Math.Min(selectLength, box.Text?.Length ?? 0);
        }, DispatcherPriority.Background);
    }
}
