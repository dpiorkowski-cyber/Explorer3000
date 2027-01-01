using System.Windows;

namespace Explorer3000;

/// <summary>
/// Komunikaty programu: to samo co <see cref="System.Windows.MessageBox"/>, ale błąd pokazany w oknie trafia też do
/// dziennika ze śladem (<see cref="Services.ErrorLog.WriteShown"/>), a angielski komunikat systemu jest zamieniony na zrozumiały. Ta klasa jest w przestrzeni nazw programu, więc wygrywa
/// z systemową w każdym jego pliku, także tam, gdzie u góry jest alias na System.Windows.MessageBox. Linux: Dialogs.Info.
/// </summary>
static class MessageBox
{
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        Services.ErrorLog.WriteShown(text);
        return System.Windows.MessageBox.Show(Services.SystemMessages.Explain(text), caption, button, icon, defaultResult);
    }

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        Services.ErrorLog.WriteShown(text);
        return System.Windows.MessageBox.Show(owner!, Services.SystemMessages.Explain(text), caption, button, icon, defaultResult);
    }
}
