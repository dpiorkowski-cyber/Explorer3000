namespace Explorer3000.Services;

/// <summary>
/// Skrót klawiszowy niezależny od frameworka okien: nazwa klawisza i modyfikatory. W <c>config.json</c> zapisywany jako
/// <c>Ctrl+Alt+Shift+Klawisz</c> (<see cref="ToString"/>), użytkownik widzi <see cref="Label"/>.
/// </summary>
public readonly record struct KeyChord(string Key, bool Ctrl = false, bool Shift = false, bool Alt = false)
{
    public bool IsEmpty => string.IsNullOrEmpty(Key);

    /// <summary>
    /// Nazwy klawiszy z <c>Avalonia.Input.Key</c> i <c>System.Windows.Input.Key</c> na wspólne. Oba typy mają po kilka nazw
    /// dla jednej wartości (Return i Enter, Prior i PageUp), a <c>ToString</c> zwraca którąkolwiek z nich.
    /// </summary>
    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Return"] = "Enter", ["Back"] = "Backspace", ["Prior"] = "PageUp", ["Next"] = "PageDown", ["Del"] = "Delete", ["Ins"] = "Insert",
        ["Apps"] = "Menu", ["Esc"] = "Escape", ["Snapshot"] = "PrintScreen",
        ["Add"] = "NumPlus", ["Subtract"] = "NumMinus", ["Multiply"] = "NumMultiply", ["Divide"] = "NumDivide", ["Decimal"] = "NumDecimal",
        ["OemPlus"] = "Plus", ["OemMinus"] = "Minus", ["OemComma"] = "Comma", ["OemPeriod"] = "Period",
        ["Oem1"] = "Semicolon", ["OemSemicolon"] = "Semicolon", ["Oem2"] = "Slash", ["OemQuestion"] = "Slash",
        ["Oem3"] = "Backquote", ["OemTilde"] = "Backquote", ["Oem4"] = "BracketLeft", ["OemOpenBrackets"] = "BracketLeft",
        ["Oem5"] = "Backslash", ["OemPipe"] = "Backslash", ["Oem6"] = "BracketRight", ["OemCloseBrackets"] = "BracketRight",
        ["Oem7"] = "Quote", ["OemQuotes"] = "Quote", ["Oem102"] = "AngleBackslash", ["OemBackslash"] = "AngleBackslash",
    };

    static readonly string[] Known =
    {
        "Enter", "Backspace", "PageUp", "PageDown", "Delete", "Insert", "Menu", "Escape", "Tab", "Space", "Home", "End",
        "Left", "Right", "Up", "Down", "Pause", "Plus", "Minus", "Comma", "Period", "Semicolon", "Slash", "Backquote",
        "BracketLeft", "BracketRight", "Backslash", "Quote", "AngleBackslash",
        "NumPlus", "NumMinus", "NumMultiply", "NumDivide", "NumDecimal",
    };

    /// <summary>Klawisze, które same (albo z Shiftem) coś wpisują: na liście plików zaczynają wyszukiwanie.</summary>
    static readonly HashSet<string> Printable = new(StringComparer.Ordinal)
    {
        "Plus", "Minus", "Comma", "Period", "Semicolon", "Slash", "Backquote", "BracketLeft", "BracketRight", "Backslash", "Quote", "AngleBackslash",
        "NumDivide", "NumDecimal",
    };

    static readonly HashSet<string> Moves = new(StringComparer.Ordinal) { "Left", "Right", "Up", "Down", "Home", "End", "PageUp", "PageDown" };

    /// <summary>Wspólna nazwa klawisza albo null, gdy to sam modyfikator lub klawisz, którego program nie obsługuje.</summary>
    static string? Canonical(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return null;
        if (Names.TryGetValue(name, out var mapped)) return mapped;
        if (name.Length == 1) return char.IsAsciiLetterOrDigit(name[0]) ? name.ToUpperInvariant() : null;
        if (name.Length == 2 && name[0] is 'D' or 'd' && char.IsAsciiDigit(name[1])) return name[1..];
        if (name[0] is 'F' or 'f' && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24) return "F" + f;
        foreach (var prefix in new[] { "NumPad", "Num" })
            if (name.Length == prefix.Length + 1 && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(name[^1])) return "Num" + name[^1];
        return Known.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Naciśnięty klawisz: nazwa z wyliczenia frameworka okien i modyfikatory. Null = sam modyfikator albo klawisz nieobsługiwany.</summary>
    public static KeyChord? FromKey(string enumName, bool ctrl, bool shift, bool alt) =>
        Canonical(enumName) is { } key ? new KeyChord(key, ctrl, shift, alt) : null;

    /// <summary>Tekst z konfiguracji, np. <c>Ctrl+Shift+P</c>. Null, gdy nie da się go odczytać.</summary>
    public static KeyChord? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        bool ctrl = false, shift = false, alt = false;
        var parts = text.Split('+');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].Trim().ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                default: return null;
            }
        }
        return FromKey(parts[^1], ctrl, shift, alt);
    }

    /// <summary>Postać do zapisu; <see cref="Parse"/> odczytuje ją z powrotem.</summary>
    public override string ToString() => IsEmpty ? "" : (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + Key;

    /// <summary>Postać dla użytkownika: w menu, dymkach i oknie skrótów.</summary>
    public string Label => IsEmpty ? "" : (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + KeyLabel;

    string KeyLabel => Key switch
    {
        "Left" => "←", "Right" => "→", "Up" => "↑", "Down" => "↓",
        "Escape" => "Esc",
        "Space" => L.T("Spacja"),
        "Menu" => L.T("klawisz menu"),
        "Plus" => "=", "Minus" => "-", "Comma" => ",", "Period" => ".", "Semicolon" => ";", "Slash" => "/", "Backquote" => "`",
        "BracketLeft" => "[", "BracketRight" => "]", "Backslash" or "AngleBackslash" => "\\", "Quote" => "'",
        "NumPlus" => "Num +", "NumMinus" => "Num -", "NumMultiply" => "Num *", "NumDivide" => "Num /", "NumDecimal" => "Num ,",
        _ => Key.Length == 4 && Key.StartsWith("Num", StringComparison.Ordinal) ? "Num " + Key[3] : Key,
    };

    bool TypesText => Key.Length == 1 || Printable.Contains(Key) || Key.Length == 4 && Key.StartsWith("Num", StringComparison.Ordinal);

    /// <summary>Bez Ctrl i Alt, a nie klawisz funkcyjny (Spacja, Delete, Tab, Num +): poza listą plików ten klawisz należy do pola albo przycisku.</summary>
    public bool NeedsList => !Ctrl && !Alt && !(Key.Length > 1 && Key[0] == 'F' && char.IsAsciiDigit(Key[1]));

    /// <summary>Skrót potrzebny do edycji tekstu (schowek, cofanie, chodzenie po słowach): w polu tekstowym zostaje polu.</summary>
    public bool EditsText => NeedsList || Ctrl && !Alt && Key is ("A" or "C" or "V" or "X" or "Z" or "Y" or "Left" or "Right" or "Up" or "Down" or "Home" or "End" or "Backspace" or "Delete" or "Insert");

    /// <summary>
    /// Dlaczego tego skrótu nie można przypisać: klawisz jest potrzebny do pisania, chodzenia po liście albo zamykania okien.
    /// Null = można.
    /// </summary>
    public string? WhyNot(bool windows)
    {
        if (IsEmpty) return L.T("Tego klawisza nie da się użyć w skrócie.");
        if (Key == "Escape") return L.T("Esc zamyka okna i wyszukiwanie, więc nie może być skrótem.");
        if (!Ctrl && !Alt)
        {
            if (TypesText) return L.T("Samo pisanie zaczyna wyszukiwanie na liście. Dodaj Ctrl albo Alt.");
            if (Moves.Contains(Key)) return L.T("Ten klawisz służy do chodzenia po liście. Dodaj Ctrl albo Alt.");
        }
        // Windows: prawy Alt (ą, ę, ł…) przychodzi jako Ctrl+Alt.
        if (windows && Ctrl && Alt && TypesText) return L.T("Ctrl+Alt z literą to w Windows prawy Alt, czyli polskie znaki.");
        if (Alt && (Key == "Tab" || Key == "F4" && !Ctrl && !Shift)) return L.T("Ten skrót należy do systemu.");
        return null;
    }
}
