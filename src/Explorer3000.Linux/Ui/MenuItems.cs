using Avalonia.Controls;

namespace Explorer3000.Linux.Ui;

public static class MenuItems
{
    /// <summary>
    /// Pozycja, której teraz nie da się użyć: zostaje na swoim miejscu, szara i z powodem w nawiasie. Powód stoi w napisie,
    /// bo wyszarzona pozycja menu nie pokazuje dymka. Null = dostępna.
    /// </summary>
    public static MenuItem Off(this MenuItem item, string? why)
    {
        item.IsEnabled = why == null;
        if (why != null) item.Header = $"{item.Header} ({why})";
        return item;
    }
}
