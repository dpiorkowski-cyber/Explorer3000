using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Gotowe motywy kolorów. Podają tylko to, co je wyróżnia: resztę wylicza <see cref="ThemeColors.Derive"/> albo zostaje
/// domyślna. Czytelność (kontrast napisów) pilnują testy. Identyfikatorów nie zmieniaj, są w <c>config.json</c>.
/// </summary>
public static class BuiltInThemes
{
    public const string Christmas = "swiateczny";

    public static readonly IReadOnlyList<ColorTheme> All = new List<ColorTheme>
    {
        new(), // domyślny
        // Choinka, czerwone bombki i złoto.
        Theme(Christmas,
            dark: "Window #13251B  Menu #1B3326  Card #12DFF5E3  Stroke #38D9B44A  Hover #1FF3E3B0  Text #FBF6E9  TextMuted #B4C6B6 " +
                  "Accent #D53D47  AccentText #E7747B  Selection #8CC22B36  Drop #59E9B949  Folder #EDBB4C  File #A9BDAE  Document #7FB2E5  Image #D79BE6  Media #63CB86 " +
                  "Archive #F0D5AE  CodeFile #7CC4E8  Program #FF8A80  Ok #5BC47A  Connected #5BC47A  Warning #F0A94A  Alert #FF8F5A  Held #D9B44A  Error #FF8A80 " + // i18n: bez tłumaczenia
                  "Prompt #E9B949  SyncCopy #5BC47A  SyncUpdate #7FB2E5  SyncDelete #FF8F5A  CompareLeft #7FB2E5  CompareRight #5BC47A  CompareDifferent #F0A94A " +
                  "GroupRun #E9B949  GraphData #DE404A  GraphFiles #E9B949",
            light: "Window #F6F3EC  Menu #FFFDF8  Card #CCFFFFFF  Stroke #3D2E7D4F  Hover #1A2E7D4F  Text #1D2A21  TextMuted #55655A " +
                   "Accent #B3202E  Selection #40B3202E  Drop #55D9A32B  Folder #CC9218  File #7C8C81  Document #2B66AB  Image #8E4BB0  Media #2E7D4F " +
                   "Archive #A98549  CodeFile #2F78B7  Program #C2392F  Ok #2E7D4F  Connected #2E7D4F  Warning #A85F00  Alert #BF4A08  Held #8A6800  Error #B3202E " + // i18n: bez tłumaczenia
                   "Prompt #B3202E  SyncCopy #2E7D4F  CompareRight #2E7D4F  GroupRun #A87600  GraphData #B3202E  GraphFiles #2E7D4F"),
        // Prawie czarna zieleń, morski akcent, bursztyn i świetliki.
        Theme("nocny-ogrod",
            dark: "Window #050C0B  Menu #0C1A17  Card #0C1A17  Stroke #17493E  Hover #1F2DD4B0  Text #E9EFEA  TextMuted #9FB3AD " +
                  "Accent #2DD4B0  OnAccent #04201A  Selection #B3105245  Drop #662DD4B0  Button #14C2D6D1  ButtonBorder #1D846E  Field #050C0B  FieldFocus #020605  FieldBorder #1D846E " +
                  "Folder #FFB547  File #9FB3AD  Document #7FF0D6  Image #E8FF9A  Media #2DD4B0  Archive #F3E9D6  CodeFile #C2FFF0  Program #FF9E7A " + // i18n: bez tłumaczenia
                  "Ok #2DD4B0  Connected #2DD4B0  Warning #FFB547  Alert #FF9E5E  Held #E8D48A  Error #FF8F7A  Prompt #FFB547  SyncUpdate #7FC4F0  SyncDelete #FF9E5E " +
                  "CompareLeft #7FC4F0  CompareDifferent #FFB547  GroupRun #E8FF9A  GraphFiles #FFB547",
            light: "Window #F1F6F3  Menu #FCFEFD  Card #CCFFFFFF  Stroke #33007063  Hover #14007063  Text #0C1A17  TextMuted #4A5F59 " +
                   "Accent #007063  Selection #33007063  Drop #552DD4B0  ButtonBorder #5C1D846E  FieldBorder #991D846E " +
                   "Folder #C98518  File #6B7F78  Document #007F8C  Image #6E7F0C  Media #007063  Archive #8A7A55  CodeFile #1D6F9E  Program #B84A28 " + // i18n: bez tłumaczenia
                   "Ok #007063  Connected #007063  Warning #945C00  Alert #B04D0C  Held #746000  Error #B3372A  Prompt #945C00  SyncUpdate #1D6F9E  SyncDelete #B04D0C " +
                   "CompareLeft #1D6F9E  CompareDifferent #945C00  GroupRun #6E7F0C  GraphFiles #B87A10"),
        // Szare futro, bursztynowe oczy, różowy nos. W jasnym kremowe futro i rudy ogon.
        Theme("koci",
            dark: "Window #1F2128  Menu #2A2D36  Card #12DCE4F5  Stroke #2ED3DAEB  Hover #1FF2A93B  Text #F3F1EE  TextMuted #AEB1BD " +
                  "Accent #F0A03C  OnAccent #241703  Selection #66C97A1E  Folder #F2B45C  File #A6ACBA  Document #8DB4EA  Image #F2A0B5  Media #9FD07A  Archive #E6D3BC  CodeFile #86C5DD " +
                  "Program #F58C7C  Ok #9FD07A  Connected #9FD07A  Warning #F2C063  Alert #FF9F66  Held #D9C36A  Error #F58C8C  Prompt #F2A0B5  GraphFiles #F2A0B5", // i18n: bez tłumaczenia
            light: "Window #FBF5EC  Menu #FFFDF9  Card #CCFFFFFF  Stroke #33A8622A  Hover #14C0651A  Text #2E2A28  TextMuted #6A605A " +
                   "Accent #A9530F  Selection #40D9802E  Folder #D98A2B  File #8A857F  Document #3A66A8  Image #B8486A  Media #4C7A25  Archive #9B7B5C  CodeFile #22748F " +
                   "Program #B93A2B  Ok #47741F  Connected #47741F  Warning #8F5A00  Alert #B34A12  Held #77620A  Error #B5303A  Prompt #B03E63  GraphFiles #B8486A"), // i18n: bez tłumaczenia
        // Granat nieba, lód i śnieg.
        Theme("zimowa-noc",
            dark: "Window #141B2B  Menu #1D273D  Card #12C9DDFF  Stroke #2E8FB8FF  Hover #1F8FB8FF  Text #EAF1FC  TextMuted #A5B5CF " +
                  "Accent #3573DB  AccentText #598FE9  Selection #803778E4  Folder #86B7F3  File #9FB0C8  Document #6FA3EE  Image #B79CF0  Media #6CCFC0  Archive #CFDCF5  CodeFile #7CD0EE " +
                  "Program #F28B9B  Ok #6CCFA5  Connected #6CCFA5  Warning #EFB062  Alert #F59A6C  Held #D9BE62  Error #F28B9B  Prompt #7A6CF0  GraphFiles #6CCFC0", // i18n: bez tłumaczenia
            light: "Window #EEF3FA  Menu #FBFDFF  Card #CCFFFFFF  Stroke #332563C9  Hover #142563C9  Text #17233A  TextMuted #52617A " +
                   "Accent #2563C9  Selection #402563C9  Folder #4B8AD6  File #75859C  Document #2F62B8  Image #7A57C2  Media #1F8577  Archive #7D90B5  CodeFile #1C7FA6 " +
                   "Program #C23F55  Ok #1F7F5C  Connected #1F7F5C  Warning #9C6000  Alert #B8501C  Held #80690A  Error #BD3148  Prompt #5B4BD6  GraphFiles #1F8577"), // i18n: bez tłumaczenia
        // Fiolet, róż i pomarańcz.
        Theme("zachod-slonca",
            dark: "Window #241828  Menu #332239  Card #14FFD9E6  Stroke #33F2A65A  Hover #1FF7B7C9  Text #FBEFF3  TextMuted #C9AFC4 " +
                  "Accent #CA4572  AccentText #E06C94  Selection #80D94A7B  Folder #F2A65A  File #BBA5BC  Document #8FA9F2  Image #D291EA  Media #7CCBA0  Archive #F3CDB4  CodeFile #8CC3F0 " +
                  "Program #FF8B7B  Ok #7CCBA0  Connected #7CCBA0  Warning #F5B461  Alert #FF9466  Held #E0C063  Error #FF8B8B  Prompt #A066F0  GraphFiles #F2A65A", // i18n: bez tłumaczenia
            light: "Window #FFF5EF  Menu #FFFCFA  Card #CCFFFFFF  Stroke #33C2416B  Hover #14C2416B  Text #35202E  TextMuted #755A6B " +
                   "Accent #B93A66  Selection #40C2416B  Folder #DE8636  File #96808F  Document #4964B8  Image #944BB5  Media #32805A  Archive #B07C5C  CodeFile #3578AE " +
                   "Program #C4412F  Ok #2F7D57  Connected #2F7D57  Warning #A35F00  Alert #BF4D14  Held #866600  Error #BF3038  Prompt #7B45CC  GraphFiles #C97527"), // i18n: bez tłumaczenia
        // Ciepłe brązy i krem.
        Theme("kawa",
            dark: "Window #211A15  Menu #2F261F  Card #12FFE9CF  Stroke #30E0B48A  Hover #1FE0B48A  Text #F4EADF  TextMuted #BBA999 " +
                  "Accent #A46837  AccentText #BC865A  Selection #80AF6F3A  Folder #DDAB69  File #B3A596  Document #8DB0D6  Image #C79ACB  Media #93BD83  Archive #E3D2BA  CodeFile #86BCCB " +
                  "Program #E88B73  Ok #93BD83  Connected #93BD83  Warning #EAB05F  Alert #F09560  Held #D4BA63  Error #EE8C7C  Prompt #C98A4B  SyncCopy #93BD83  CompareRight #93BD83  GraphFiles #93BD83", // i18n: bez tłumaczenia
            light: "Window #F7F0E6  Menu #FFFBF5  Card #CCFFFDF9  Stroke #338A5528  Hover #148A5528  Text #2F241B  TextMuted #6B5B4C " +
                   "Accent #8A5528  Selection #408A5528  Folder #BC8038  File #8E8072  Document #3C6796  Image #87588F  Media #4F7B40  Archive #9A7F5B  CodeFile #35728A " +
                   "Program #B24A30  Ok #467539  Connected #467539  Warning #965E00  Alert #B04E14  Held #7D6600  Error #AE3A2A  Prompt #8A5528  SyncCopy #467539  CompareRight #467539  GraphFiles #467539"), // i18n: bez tłumaczenia
        // Do słabszego wzroku i mocnego słońca: czyste tła, pełne ramki, jaskrawe kolory.
        Theme("wysoki-kontrast",
            dark: "Window #000000  Menu #0D0D0D  Card #000000  Stroke #A6FFFFFF  Hover #40FFFFFF  Text #FFFFFF  TextMuted #E0E0E0 " +
                  "Accent #FFD500  OnAccent #000000  Selection #0B5CC4  Drop #99B38F00  Button #1A1A1A  ButtonHover #3A3A3A  ButtonBorder #A6FFFFFF  Field #000000  FieldFocus #000000  FieldBorder #CCFFFFFF " +
                  "Folder #FFC83D  File #D6D6D6  Document #7DB7FF  Image #E0A3FF  Media #5CE68A  Archive #F2E3FF  CodeFile #7DDCFF  Program #FF9C94 " + // i18n: bez tłumaczenia
                  "Ok #5CE68A  Connected #5CE68A  Warning #FFB84D  Alert #FF9A5C  Held #FFE066  Error #FF9C94  Prompt #FFD500  SyncCopy #5CE68A  SyncUpdate #7DB7FF  SyncDelete #FF9A5C " +
                  "CompareLeft #7DB7FF  CompareRight #5CE68A  CompareDifferent #FFB84D  GroupRun #E0A3FF  GraphData #FFD500  GraphFiles #7DDCFF  GraphGrid #66FFFFFF",
            light: "Window #FFFFFF  Menu #FFFFFF  Card #FFFFFF  Stroke #99000000  Hover #26000000  Text #000000  TextMuted #303030 " +
                   "Accent #0046A8  OnAccent #FFFFFF  Selection #A9CCFF  Drop #FFD54D  Button #F0F0F0  ButtonHover #D6D6D6  ButtonBorder #99000000  Field #FFFFFF  FieldFocus #FFFFFF  FieldBorder #CC000000 " +
                   "Folder #A86400  File #4A4A4A  Document #0B4E9E  Image #7A1FA8  Media #0B6B33  Archive #6A4BA8  CodeFile #005F8A  Program #B00020 " + // i18n: bez tłumaczenia
                   "Ok #0B6B33  Connected #0B6B33  Warning #8A4B00  Alert #A63A00  Held #6B5600  Error #B00020  Prompt #5B2BC4  SyncCopy #0B6B33  SyncUpdate #0B4E9E  SyncDelete #A63A00 " +
                   "CompareLeft #0B4E9E  CompareRight #0B6B33  CompareDifferent #8A4B00  GroupRun #7A1FA8  GraphData #0046A8  GraphFiles #0B6B33  GraphGrid #66000000"),
    };

    static string Root(ColorTheme? theme) => theme == null ? "" : theme.BasedOn.Length > 0 ? theme.BasedOn : theme.Id;

    /// <summary>Wzór w tle okna: z gotowego motywu, także gdy użytkownik zmienił w nim kolory i zapisał jako własny. Obrazek go zastępuje.</summary>
    public static WindowPattern PatternOf(ColorTheme? theme) => theme?.Picture == null && Root(theme) == "koci" ? WindowPattern.Paws : WindowPattern.None;

    /// <summary>Obrazek w tle okna: własny motywu albo ten z gotowego, z którego powstał.</summary>
    public static ThemePicture? PictureOf(ColorTheme? theme) => theme?.Picture ?? (Root(theme) == Christmas ? WinterNight.Value : null);

    static readonly Lazy<ThemePicture> WinterNight = new(() =>
    {
        using var file = typeof(BuiltInThemes).Assembly.GetManifestResourceStream("zimowa-noc.png")!;
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return new ThemePicture(data, Tiled: false, Dim: 65);
    });

    static ColorTheme Theme(string id, string dark, string light)
    {
        static Dictionary<string, string> Read(string text)
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var colors = new Dictionary<string, string>();
            for (int i = 0; i + 1 < parts.Length; i += 2) colors.Add(parts[i], parts[i + 1]);
            return colors;
        }
        return new ColorTheme { Id = id, Dark = Read(dark), Light = Read(light) };
    }

    internal static string? NameOf(string id) => id switch
    {
        "" => L.T("Domyślny"),
        Christmas => L.T("Świąteczny"),
        "nocny-ogrod" => L.T("Nocny Ogród"),
        "koci" => L.T("Koci"),
        "zimowa-noc" => L.T("Zimowa noc"),
        "zachod-slonca" => L.T("Zachód słońca"),
        "kawa" => L.T("Kawa"),
        "wysoki-kontrast" => L.T("Wysoki kontrast"),
        _ => null,
    };
}
