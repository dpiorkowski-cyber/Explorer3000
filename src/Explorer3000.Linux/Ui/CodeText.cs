using Avalonia.Controls.Documents;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Tekst z kolorami składni (<see cref="CodeColors"/>) w barwach bieżącego motywu.</summary>
static class CodeText
{
    public static readonly FontFamily Mono = new("monospace");

    static IBrush BrushFor(CodeColors.Kind kind) => kind switch
    {
        CodeColors.Kind.Keyword => Look.AccentText,
        CodeColors.Kind.String or CodeColors.Kind.Added => Look.Ok,
        CodeColors.Kind.Comment => Look.Muted,
        CodeColors.Kind.Number => Look.Warning,
        CodeColors.Kind.Removed => Look.Error,
        _ => Look.GraphData,
    };

    public static InlineCollection Inlines(string text, string? language)
    {
        var inlines = new InlineCollection();
        int end = 0;
        foreach (var t in CodeColors.Tokenize(text, language))
        {
            if (t.Start > end) inlines.Add(new Run(text[end..t.Start]));
            inlines.Add(new Run(text.Substring(t.Start, t.Length)) { Foreground = BrushFor(t.Kind) });
            end = t.Start + t.Length;
        }
        if (end < text.Length) inlines.Add(new Run(text[end..]));
        return inlines;
    }
}
