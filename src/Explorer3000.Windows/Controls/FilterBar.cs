using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Przyciski z licznikami nad listą: który rodzaj wierszy pokazać i ile ich jest (tylko tu, nigdzie obok). Wszystkie są od początku i mają stałą szerokość, a rodzaj
/// bez wierszy jest szary, więc lista pod nimi stoi także wtedy, gdy przychodzi wynik. Linux: <c>FilterBar</c>.
/// </summary>
public sealed class FilterBar<T> : WrapPanel where T : struct
{
    const int Shown = 99_999;
    readonly List<(T Value, string Label, ToggleButton Button)> _filters = new();
    readonly T _first;

    /// <param name="sized">Przyciski, które obok liczby mówią też, ile to zajmuje.</param>
    public FilterBar(IEnumerable<(T Value, string Label)> filters, params T[] sized)
    {
        foreach (var (value, label) in filters)
        {
            var b = new ToggleButton { Content = label, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
            Steady.Captions(b, label, $"{label} {Shown:N0}+" + (sized.Contains(value) ? " · " + Fmt.Size(888L << 30) : ""));
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => Select(value);
            _filters.Add((value, label, b));
            Children.Add(b);
        }
        _first = Selected = _filters[0].Value;
        Clear();
    }

    public T Selected { get; private set; }

    /// <summary>Użytkownik wybrał inny rodzaj.</summary>
    public event Action? Changed;

    /// <summary>Wyników jeszcze nie ma: przyciski bez liczb, szare.</summary>
    public void Clear() => Show(_ => null);

    /// <summary>Ile wierszy ma każdy rodzaj.</summary>
    public void SetCounts(Func<T, int> count, Func<T, long?>? bytes = null) => Show(v => count(v), bytes);

    void Show(Func<T, int?> count, Func<T, long?>? bytes = null)
    {
        foreach (var (value, label, button) in _filters)
        {
            int? n = count(value);
            var size = n > 0 && bytes?.Invoke(value) is { } b ? " · " + Fmt.Size(b) : "";
            button.Content = n == null ? label : $"{label} {(n > Shown ? $"{Shown:N0}+" : $"{n:N0}")}{size}";
            button.IsEnabled = n > 0;
            button.ToolTip = n switch
            {
                null => L.T("Będzie dostępne, gdy program skończy"),
                0 => L.T("Nie ma takich pozycji"),
                > Shown => $"{n:N0}",
                _ => null,
            };
        }
        if (_filters.First(f => f.Value.Equals(Selected)).Button is { IsEnabled: false }) Selected = _first;
        Mark();
    }

    void Select(T value)
    {
        Selected = value;
        Mark();
        Changed?.Invoke();
    }

    void Mark()
    {
        foreach (var (value, _, button) in _filters) button.IsChecked = value.Equals(Selected);
    }
}
