using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Udostępnienie założone poza programem (udział Windows, serwer FTP): najpierw, czy działa i jaki adres wpisać, na końcu,
/// skąd program o nim wie. Linux: <c>ShareUi.SystemDetails</c>.
/// </summary>
public sealed class SystemServiceDialog : DialogBase
{
    public SystemServiceDialog(SystemService svc) : base(svc.Name, 620)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var state = Pieces.Text(svc.Running switch { true => L.T("działa"), false => L.T("zatrzymane"), _ => L.T("nie wiadomo, czy działa") }, 16, bold: true);
        if (svc.Running == true) state.Foreground = Look.Ok;
        body.Children.Add(Pieces.FormRow(L.T("Stan"), 90, state));
        body.Children.Add(Pieces.FormRow(L.T("Folder"), 90, new TextBox { Text = svc.Where, IsReadOnly = true, Height = 34, MinHeight = 0 }));
        var addresses = SystemServices.Addresses(svc);
        var copies = CopyRow.Grid(90);
        copies.Margin = new Thickness(0, 6, 0, 0);
        new CopyRow(copies, L.T("Adres"), addresses.Count > 1 ? 2 : 1).Set(addresses.Count > 0 ? string.Join("\n", addresses) : null,
            addresses.Count > 0 ? null : L.T("Ten komputer nie jest teraz w sieci."), L.T("Ten komputer nie jest teraz w sieci."));
        body.Children.Add(copies);
        void Text(string text, Brush? color = null, bool muted = false)
        {
            var t = Pieces.Text(text, 13, muted: muted, color: color);
            t.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(t);
        }
        Text(L.T("Adres wpisz na drugim urządzeniu w tej samej sieci."), muted: true);
        foreach (var warning in svc.Warnings) Text("⚠ " + warning, Look.Warning);
        foreach (var info in svc.Info) Text("• " + info);
        Text(SystemServices.About(svc), muted: true);
        body.Children.Add(Buttons(Cancel(L.T("Zamknij"))));
        SetBody(body);
    }
}
