using System.Windows.Documents;
using System.Windows.Media;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>Tekst z kolorami składni (<see cref="CodeColors"/>) w barwach bieżącego motywu.</summary>
static class CodeText
{
    // Długa lista: dokument (FlowDocument) kończy program, gdy nie znajdzie żadnej z czcionek (np. pod Wine).
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New, Tahoma");

    static Brush BrushFor(CodeColors.Kind kind) => kind switch
    {
        CodeColors.Kind.Keyword => Look.AccentText,
        CodeColors.Kind.String or CodeColors.Kind.Added => Look.Ok,
        CodeColors.Kind.Comment => Look.Muted,
        CodeColors.Kind.Number => Look.Warning,
        CodeColors.Kind.Removed => Look.Error,
        _ => Look.GraphData,
    };

    public static IEnumerable<Inline> Inlines(string text, string? language)
    {
        int end = 0;
        foreach (var t in CodeColors.Tokenize(text, language))
        {
            if (t.Start > end) yield return new Run(text[end..t.Start]);
            yield return new Run(text.Substring(t.Start, t.Length)) { Foreground = BrushFor(t.Kind) };
            end = t.Start + t.Length;
        }
        if (end < text.Length) yield return new Run(text[end..]);
    }
}
