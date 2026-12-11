using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Wspólna podstawa okien budowanych w kodzie: pasek tytułu WPF-UI + treść.</summary>
public abstract class DialogBase : FluentWindow
{
    protected DialogBase(string title, double width)
    {
        Title = title;
        Width = width;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        // „Zawsze na wierzchu”: okna bez właściciela (panel, historia, synchronizacja) inaczej chowałyby się pod głównym.
        Topmost = App.Config?.AlwaysOnTop == true;
    }

    protected void SetBody(UIElement body)
    {
        var root = new DockPanel();
        var bar = new TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;
    }

    protected static TextBlock Label(string text, bool secondary = false, double size = 14)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }
}
