using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Android.Services;

using Button = Avalonia.Controls.Button;

namespace Explorer3000.Android.Ui;

/// <summary>Główny widok: panel plików albo - bez dostępu do pamięci - prośba o dostęp.</summary>
public sealed class MainView : ContentControl
{
    FilePane? _pane;
    TopLevel? _top;

    public MainView()
    {
        App.Resumed += Update;
        Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top != null) _top.BackRequested += OnBack;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_top != null) _top.BackRequested -= OnBack;
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    void OnBack(object? sender, RoutedEventArgs e)
    {
        if (_pane != null && ReferenceEquals(Content, _pane) && _pane.GoUp()) e.Handled = true;
    }

    /// <summary>Po starcie i po powrocie do programu (np. z ustawień, gdzie właśnie włączono dostęp).</summary>
    void Update()
    {
        if (StorageAccess.Granted)
        {
            if (_pane == null) Content = _pane = new FilePane();
            else _pane.Refresh();
        }
        else
        {
            Content = AccessRequest();
        }
    }

    static Control AccessRequest()
    {
        var button = new Button
        {
            Content = L.T("Zezwól na dostęp do plików"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 10),
            Classes = { "accent" },
        };
        button.Click += (_, _) =>
        {
            if (MainActivity.Current is { } activity) StorageAccess.Request(activity);
        };
        return new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Explorer3000", FontSize = 28, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = L.T("Menedżer plików potrzebuje dostępu do wszystkich plików w telefonie i na karcie SD. Po dotknięciu przycisku włącz „Zezwól na dostęp do wszystkich plików” i wróć do programu."),
                    TextWrapping = TextWrapping.Wrap,
                },
                button,
            },
        };
    }
}
