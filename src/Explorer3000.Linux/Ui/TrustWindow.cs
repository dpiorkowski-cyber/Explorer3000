using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Czy to na pewno Twój serwer?”: to samo okno dla serwera SSH, certyfikatu i podłączania dysku. Mówi, kiedy wystarczy
/// kliknąć, a kiedy trzeba najpierw porównać odcisk. Jak go odczytać na serwerze i szczegóły techniczne są pod „?”.
/// </summary>
public sealed class TrustWindow : DialogWindow
{
    /// <param name="why">Co się stanie po zaufaniu.</param>
    /// <param name="problem">Dlaczego system pyta (certyfikat); null = po prostu nowy serwer.</param>
    /// <param name="fingerprint">Null = nie wiadomo, więc nie ma czego porównać.</param>
    public TrustWindow(string server, string why, string? problem, string? fingerprint, string help) : base(L.T($"Pierwsze połączenie z {server}"), 620)
    {
        Body.Children.Add(Look.Text(L.T("Czy to na pewno Twój serwer?"), 16, bold: true));
        Body.Children.Add(Look.Text(why, 13));
        if (problem != null) Body.Children.Add(Look.Text(problem, 13));

        var cases = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 8, Margin = new Thickness(0, 6) };
        void Case(int row, string when, string what)
        {
            var left = Look.Text(when, 13, bold: true);
            var right = Look.Text(what, 13);
            Grid.SetRow(left, row);
            Grid.SetRow(right, row);
            Grid.SetColumn(right, 1);
            cases.Children.Add(left); // układ: przy budowaniu okna, przed pokazaniem
            cases.Children.Add(right);
        }
        Case(0, L.T("Twój komputer, sieć domowa"), L.T("Zwykle wystarczy połączyć."));
        Case(1, L.T("Przez internet albo cudzy serwer"), L.T("Najpierw porównaj odcisk z tym, który poda właściciel."));
        Body.Children.Add(cases);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*,Auto,Auto") };
        var label = Look.Text(L.T("Odcisk"), 13, muted: true);
        label.VerticalAlignment = VerticalAlignment.Center;
        var box = Pieces.Fingerprint(fingerprint ?? L.T("Serwer go nie podał."), 13);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        var copy = Pieces.CopyButton(() => fingerprint ?? "");
        Pieces.Enable(copy, fingerprint != null, L.T("Nie ma czego kopiować."));
        var how = new HelpMark(L.T("Jak odczytać odcisk na serwerze?"), help);
        Control[] cells = [label, box, copy, how];
        for (int i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            if (i > 1) (cells[i].Margin, cells[i].VerticalAlignment) = (new Thickness(6, 0, 0, 0), VerticalAlignment.Top);
            row.Children.Add(cells[i]);
        }
        Body.Children.Add(row);
    }

    public bool Trusted { get; private set; }

    public async Task<bool> AskAsync(Window owner)
    {
        AddButton(L.T("Ufam, połącz"), () => { Trusted = true; Close(true); }, primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
        await ShowOverAsync(owner); // połączenie może wracać, gdy okno jest schowane w tle
        return Trusted;
    }
}
