using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>„Pliki już istnieją”: który plik jest nowszy, co zrobić z każdym i czy stare wersje idą do kosza. Linux: <c>Ui/ConflictDialog.cs</c>.</summary>
public sealed class ConflictDialog : DialogBase
{
    const double RowHeight = 52;
    const int Shown = 7; // tyle plików widać bez przewijania
    static readonly double[] Widths = [215, 215, 170]; // kolumny za nazwą, takie same w nagłówku i w wierszu

    /// <summary>Prawda z <c>ShowDialog</c>: wybory są w planie. Fałsz: anulowano.</summary>
    public ConflictDialog(TransferPlan plan, ConflictTable table) : base(L.T("Pliki już istnieją"), 940)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var header = new Grid { Margin = new Thickness(13, 12, 19, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var width in Widths) header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        string[] titles = [L.T("Plik"), plan.IsMove ? L.T("Przenoszony") : L.T("Kopiowany"), L.T("Ten, który już tam jest"), L.T("Co zrobić")];
        for (int i = 0; i < titles.Length; i++)
        {
            var title = Pieces.Text(titles[i], 13, bold: true);
            Grid.SetColumn(title, i);
            header.Children.Add(title);
        }

        // Liczba plików się nie zmienia, więc wysokość wybiera się raz.
        var list = Pieces.ReadOnlyRows(table.Rows, RowTemplate, RowHeight * Math.Min(table.Rows.Count, Shown) + 2);

        var all = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var label = Pieces.Text(L.T("Dla wszystkich:"), 13);
        label.VerticalAlignment = VerticalAlignment.Center;
        all.Children.Add(label);
        void ForAll(string text, Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
            b.Click += (_, _) => click();
            all.Children.Add(b);
        }
        ForAll(L.T("Zastąp tylko starsze"), table.ReplaceOlder);
        ForAll(L.T("Zastąp"), () => table.SetAll(ConflictChoice.Replace));
        ForAll(L.T("Pomiń"), () => table.SetAll(ConflictChoice.Skip));
        ForAll(L.T("Zachowaj oba"), () => table.SetAll(ConflictChoice.KeepBoth));

        // Przełącznik stoi nad przyciskami, a zdanie pod nim ma stałe miejsce: mówi, ile to kosztuje, albo czemu się nie da.
        var keep = new CheckBox { Content = L.T("Zachowaj stare wersje w koszu"), Margin = new Thickness(0, 12, 0, 0) };
        var why = Steady.Line(Pieces.Text("", 13));
        why.Margin = new Thickness(28, 0, 0, 0);

        var go = Primary("", () =>
        {
            table.Apply(plan);
            DialogResult = true;
        });
        Steady.Captions(go, table.LongestAction);
        void Refresh()
        {
            go.Content = table.Action;
            keep.IsChecked = table.Keep;
            Pieces.Enable(keep, table.CanKeep, table.KeepText);
            why.Text = table.KeepText;
            if (table.KeepWarns) why.Foreground = Look.Warning;
            else why.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        }
        Refresh();
        table.Changed += Refresh;
        Closed += (_, _) => table.Changed -= Refresh;
        keep.Click += (_, _) => table.SetKeep(keep.IsChecked == true);

        SetBody(new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { Label(table.Intro), header, Card(list, new Thickness(4)), all, keep, why, Buttons(go, Cancel()) } });
    }

    static readonly DataTemplate RowTemplate = (DataTemplate)XamlReader.Parse($$"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Grid Height="{{RowHeight}}">
            <Grid.ColumnDefinitions>
              <ColumnDefinition /><ColumnDefinition Width="{{Widths[0]}}" /><ColumnDefinition Width="{{Widths[1]}}" /><ColumnDefinition Width="{{Widths[2]}}" />
            </Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Name, Mode=OneTime}" FontSize="13" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" Margin="0,0,12,0" />
            {{Version(1, "Source")}}
            {{Version(2, "Dest")}}
            <ComboBox Grid.Column="3" x:Name="Choice" VerticalAlignment="Center" SelectedIndex="{Binding Choice, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}">
              {{string.Concat(new[] { L.T("Zastąp"), L.T("Pomiń"), L.T("Zachowaj oba") }.Select(o => $"<ComboBoxItem Content=\"{System.Security.SecurityElement.Escape(o)}\" />"))}}
            </ComboBox>
          </Grid>
        </DataTemplate>
        """);

    /// <summary>Data i rozmiar jednego z dwóch plików; nowszy jest pogrubiony i ma dopisek.</summary>
    static string Version(int column, string side) => $$"""
        <StackPanel Grid.Column="{{column}}" VerticalAlignment="Center" Margin="0,0,8,0">
          <StackPanel Orientation="Horizontal">
            <TextBlock Text="{Binding {{side}}Date, Mode=OneTime}" FontSize="13">
              <TextBlock.Style>
                <Style TargetType="TextBlock">
                  <Style.Triggers><DataTrigger Binding="{Binding {{side}}Newer, Mode=OneTime}" Value="True"><Setter Property="FontWeight" Value="SemiBold" /></DataTrigger></Style.Triggers>
                </Style>
              </TextBlock.Style>
            </TextBlock>
            <TextBlock Text="{Binding {{side}}Mark, Mode=OneTime}" FontSize="13" FontWeight="SemiBold" Foreground="{DynamicResource E3AccentTextBrush}" />
          </StackPanel>
          <TextBlock Text="{Binding {{side}}Size, Mode=OneTime}" FontSize="13" TextTrimming="CharacterEllipsis" />
        </StackPanel>
        """;
}
