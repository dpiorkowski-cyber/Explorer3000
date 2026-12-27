using Explorer3000.Services;
using Kind = Explorer3000.Services.CodeColors.Kind;

namespace Explorer3000.Core.Tests;

public class CodeColorsTests
{
    static string Show(string text, string language) =>
        string.Join(" ", CodeColors.Tokenize(text, language).Select(t => $"{t.Kind}:{text.Substring(t.Start, t.Length)}"));

    [Theory]
    [InlineData("a.cs", "csharp")]
    [InlineData("Dockerfile", "docker")]
    [InlineData("Makefile", "make")]
    [InlineData(".bashrc", "shell")]
    [InlineData("x.YAML", "yaml")]
    [InlineData("notatka.txt", null)]
    public void Language_comes_from_the_file_name(string name, string? language) => Assert.Equal(language, CodeColors.LanguageFor(name));

    [Fact]
    public void C_like_code_knows_comments_strings_numbers_and_keywords() => Assert.Equal(
        "Keyword:public Type:int Number:1_000 Type:var String:\"a // b\" Comment:// koniec Comment:/* dwa\n */ Keyword:return",
        Show("public int x = 1_000; var s = \"a // b\"; // koniec\n/* dwa\n */ return", "csharp"));

    [Fact]
    public void Shell_hash_inside_a_word_is_not_a_comment() =>
        Assert.Equal("Keyword:echo String:'a\\' Comment:# tak", Show("echo ${#x} 'a\\' # tak", "shell"));

    [Fact]
    public void An_unclosed_quote_does_not_swallow_the_rest() =>
        Assert.Equal("Name:a Name:b String:\"x\"", Show("a: it's fine\nb: \"x\"", "yaml"));

    [Fact]
    public void Data_files_mark_keys() => Assert.Equal("Name:\"a\" Number:1 Name:\"b\" String:\"c\" Keyword:true",
        Show("{\"a\": 1, \"b\": \"c\" , true}", "json"));

    [Fact]
    public void Ini_sections_and_keys() => Assert.Equal("Type:[Unit] Name:Description String:\"a\" Comment:# x", Show("[Unit]\nDescription=\"a\" # x", "ini"));

    [Fact]
    public void Markup_colors_tags_attributes_and_comments_but_not_text() => Assert.Equal(
        "Comment:<!-- k --> Keyword:<a Name:href String:'x' Keyword:> Keyword:</a Keyword:>",
        Show("<!-- k --> <a href='x'>it's</a>", "markup"));

    [Fact]
    public void Diff_colors_whole_lines() => Assert.Equal("Comment:@@ -1 +1 @@ Removed:-a Added:+b", Show("@@ -1 +1 @@\n-a\n+b\n c", "diff"));

    [Fact]
    public void Python_triple_quotes_span_lines() => Assert.Equal("Keyword:def String:\"\"\"a\nb\"\"\" Keyword:pass", Show("def f():\n \"\"\"a\nb\"\"\"\n pass", "python"));

    [Fact]
    public void Css_marks_properties_but_not_pseudo_classes() =>
        Assert.Equal("Name:color Comment:/* c */", Show("a:hover {\n  color: red; /* c */\n}", "css"));

    /// <summary>Losowe śmieci: kawałki są po kolei, w granicach tekstu i niepuste, a skaner się nie zapętla.</summary>
    [Fact]
    public void Tokens_never_overlap_or_leave_the_text()
    {
        var random = new Random(7);
        const string alphabet = "ab1 _$\n\t\"'`/\\*#-<>!?=:;.{}[]@+\r\u0105";
        foreach (var language in new[] { "csharp", "python", "shell", "sql", "json", "yaml", "toml", "ini", "css", "markup", "diff", "lua", "rust", "powershell" })
            for (int round = 0; round < 300; round++)
            {
                var text = new string(Enumerable.Range(0, random.Next(0, 80)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
                int end = 0;
                foreach (var t in CodeColors.Tokenize(text, language))
                {
                    Assert.True(t.Start >= end && t.Length > 0 && t.Start + t.Length <= text.Length, $"{language}: {text}");
                    end = t.Start + t.Length;
                }
            }
    }
}
