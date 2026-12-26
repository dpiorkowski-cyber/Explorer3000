using Explorer3000.Services.Portal;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services.Portal;

/// <summary>Wynik okna wyboru w postaci gotowej do odesłania przez D-Bus.</summary>
public sealed record ChooserResult(
    uint Response,
    IReadOnlyList<string> Uris,
    IReadOnlyList<(string Id, string Value)> Choices,
    PortalFilter? CurrentFilter)
{
    public const uint Success = 0;
    public const uint Cancelled = 1;
    public const uint Other = 2;

    public static readonly ChooserResult Cancel = new(Cancelled, Array.Empty<string>(), Array.Empty<(string, string)>(), null);
    public static readonly ChooserResult Failed = new(Other, Array.Empty<string>(), Array.Empty<(string, string)>(), null);
}

/// <summary>Wartość wariantu D-Bus: sygnatura i wartość (drzewo z <see cref="DbusValues.Read"/>).</summary>
public sealed record DbusVariant(string Signature, object? Value);

/// <summary>Słownik D-Bus z zachowaną kolejnością wpisów.</summary>
public sealed class DbusDict : List<(object Key, object? Value)>;

/// <summary>
/// Odczyt i zapis wartości D-Bus według sygnatury, na niskopoziomowym <see cref="Reader"/> / <see cref="MessageWriter"/>.
/// Własne drzewo zamiast <c>VariantValue</c>: wartości są kopiowane w całości przy odczycie (okno trwa długo,
/// a bufor wiadomości wraca do puli), mają jawną sygnaturę, więc opcje i wyniki można przekazać do backendu gtk
/// bez zmian, i mają limity zagnieżdżenia i rozmiaru.
/// Drzewo: liczby, bool, string, byte[] (<c>ay</c>), object?[] (tablice i struktury), <see cref="DbusDict"/>, <see cref="DbusVariant"/>.
/// </summary>
public static class DbusValues
{
    const int MaxDepth = 32;
    const int MaxItems = 10000;

    // ------------------------------------------------------------------ odczyt

    /// <summary>Słownik opcji <c>a{sv}</c>.</summary>
    public static Dictionary<string, DbusVariant> ReadOptions(ref Reader r)
    {
        var result = new Dictionary<string, DbusVariant>(StringComparer.Ordinal);
        var end = r.ReadDictionaryStart();
        int n = 0;
        while (r.HasNext(end))
        {
            if (++n > MaxItems) throw new InvalidDataException(L.T("Za dużo opcji."));
            r.AlignStruct();
            var key = r.ReadString();
            var sig = r.ReadSignatureAsString();
            int i = 0;
            var value = ReadValue(ref r, sig, ref i, 0);
            if (i != sig.Length) throw new InvalidDataException(L.T($"Nieprawidłowa sygnatura wariantu: {sig}"));
            result[key] = new DbusVariant(sig, value);
        }
        return result;
    }

    /// <summary>Jedna wartość o podanej sygnaturze, np. <c>a{sa{sv}}</c>.</summary>
    public static object? Read(ref Reader r, string signature)
    {
        int i = 0;
        return ReadValue(ref r, signature, ref i, 0);
    }

    static object? ReadValue(ref Reader r, string sig, ref int i, int depth)
    {
        if (depth > MaxDepth) throw new InvalidDataException(L.T("Za głęboko zagnieżdżona wartość."));
        if (i >= sig.Length) throw new InvalidDataException(L.T("Niepełna sygnatura."));
        char c = sig[i++];
        switch (c)
        {
            case 'y': return r.ReadByte();
            case 'b': return r.ReadBool();
            case 'n': return r.ReadInt16();
            case 'q': return r.ReadUInt16();
            case 'i': return r.ReadInt32();
            case 'u': return r.ReadUInt32();
            case 'x': return r.ReadInt64();
            case 't': return r.ReadUInt64();
            case 'd': return r.ReadDouble();
            case 's': return r.ReadString();
            case 'o': return r.ReadObjectPathAsString();
            case 'g': return r.ReadSignatureAsString();
            case 'v':
                {
                    var inner = r.ReadSignatureAsString();
                    int j = 0;
                    var v = ReadValue(ref r, inner, ref j, depth + 1);
                    if (j != inner.Length) throw new InvalidDataException(L.T($"Nieprawidłowa sygnatura wariantu: {inner}"));
                    return new DbusVariant(inner, v);
                }
            case '(':
                {
                    r.AlignStruct();
                    var fields = new List<object?>();
                    while (i < sig.Length && sig[i] != ')') fields.Add(ReadValue(ref r, sig, ref i, depth + 1));
                    if (i >= sig.Length) throw new InvalidDataException(L.T("Niezamknięta struktura."));
                    i++;
                    return fields.ToArray();
                }
            case 'a':
                {
                    if (i >= sig.Length) throw new InvalidDataException(L.T("Niepełna sygnatura tablicy."));
                    if (sig[i] == 'y')
                    {
                        i++;
                        return r.ReadArrayOfByte();
                    }
                    if (sig[i] == '{')
                    {
                        int keyStart = i + 1;
                        int keyEnd = keyStart;
                        SkipType(sig, ref keyEnd);
                        int valueEnd = keyEnd;
                        SkipType(sig, ref valueEnd);
                        if (valueEnd >= sig.Length || sig[valueEnd] != '}') throw new InvalidDataException(L.T("Nieprawidłowy słownik."));
                        var dict = new DbusDict();
                        var end = r.ReadDictionaryStart();
                        while (r.HasNext(end))
                        {
                            if (dict.Count >= MaxItems) throw new InvalidDataException(L.T("Za duży słownik."));
                            r.AlignStruct();
                            int k = keyStart;
                            var key = ReadValue(ref r, sig, ref k, depth + 1) ?? throw new InvalidDataException(L.T("Pusty klucz."));
                            int v = keyEnd;
                            dict.Add((key, ReadValue(ref r, sig, ref v, depth + 1)));
                        }
                        i = valueEnd + 1;
                        return dict;
                    }
                    int elemStart = i;
                    int elemEnd = i;
                    SkipType(sig, ref elemEnd);
                    var items = new List<object?>();
                    var arrEnd = r.ReadArrayStart(TypeOf(sig[elemStart]));
                    while (r.HasNext(arrEnd))
                    {
                        if (items.Count >= MaxItems) throw new InvalidDataException(L.T("Za duża tablica."));
                        int k = elemStart;
                        items.Add(ReadValue(ref r, sig, ref k, depth + 1));
                    }
                    i = elemEnd;
                    return items.ToArray();
                }
            default:
                throw new InvalidDataException(L.T($"Nieobsługiwany typ D-Bus '{c}'."));
        }
    }

    /// <summary>Przesuwa <paramref name="i"/> za jeden pełny typ w sygnaturze.</summary>
    static void SkipType(string sig, ref int i)
    {
        if (i >= sig.Length) throw new InvalidDataException(L.T("Niepełna sygnatura."));
        char c = sig[i++];
        if (c == 'a')
        {
            SkipType(sig, ref i);
            return;
        }
        if (c is '(' or '{')
        {
            char close = c == '(' ? ')' : '}';
            while (i < sig.Length && sig[i] != close) SkipType(sig, ref i);
            if (i >= sig.Length) throw new InvalidDataException(L.T("Niezamknięty typ złożony."));
            i++;
        }
    }

    static DBusType TypeOf(char c) => c switch
    {
        'y' => DBusType.Byte,
        'b' => DBusType.Bool,
        'n' => DBusType.Int16,
        'q' => DBusType.UInt16,
        'i' => DBusType.Int32,
        'u' => DBusType.UInt32,
        'x' => DBusType.Int64,
        't' => DBusType.UInt64,
        'd' => DBusType.Double,
        's' => DBusType.String,
        'o' => DBusType.ObjectPath,
        'g' => DBusType.Signature,
        'v' => DBusType.Variant,
        'a' => DBusType.Array,
        '(' => DBusType.Struct,
        '{' => DBusType.DictEntry,
        _ => throw new InvalidDataException(L.T($"Nieobsługiwany typ D-Bus '{c}'.")),
    };

    // ------------------------------------------------------------------ do parsera opcji

    /// <summary>Zwykłe typy dla <see cref="FileChooserRequest.Parse"/>: warianty rozpakowane, słowniki jako Dictionary.</summary>
    public static object? ToPlain(object? value, int depth = 0)
    {
        if (depth > MaxDepth) return null;
        return value switch
        {
            DbusVariant v => ToPlain(v.Value, depth + 1),
            byte[] b => b,
            object?[] arr => arr.Select(x => ToPlain(x, depth + 1)).ToArray(),
            DbusDict d => d.Where(e => ToPlain(e.Key, depth + 1) != null)
                .GroupBy(e => ToPlain(e.Key, depth + 1)!)
                .ToDictionary(g => g.Key, g => ToPlain(g.Last().Value, depth + 1)),
            _ => value,
        };
    }

    // ------------------------------------------------------------------ zapis

    /// <summary>Zapis <c>a{sv}</c> (np. opcje przekazywane do backendu gtk albo jego wyniki odsyłane dalej).</summary>
    public static void WriteOptions(ref MessageWriter w, IReadOnlyDictionary<string, DbusVariant> options)
    {
        var dict = w.WriteDictionaryStart();
        foreach (var (key, v) in options)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString(key);
            w.WriteSignature(v.Signature);
            int i = 0;
            WriteValue(ref w, v.Signature, ref i, v.Value);
        }
        w.WriteDictionaryEnd(dict);
    }

    static void WriteValue(ref MessageWriter w, string sig, ref int i, object? value)
    {
        char c = sig[i++];
        switch (c)
        {
            case 'y': w.WriteByte(Convert.ToByte(value)); break;
            case 'b': w.WriteBool(value is true); break;
            case 'n': w.WriteInt16(Convert.ToInt16(value)); break;
            case 'q': w.WriteUInt16(Convert.ToUInt16(value)); break;
            case 'i': w.WriteInt32(Convert.ToInt32(value)); break;
            case 'u': w.WriteUInt32(Convert.ToUInt32(value)); break;
            case 'x': w.WriteInt64(Convert.ToInt64(value)); break;
            case 't': w.WriteUInt64(Convert.ToUInt64(value)); break;
            case 'd': w.WriteDouble(Convert.ToDouble(value)); break;
            case 's': w.WriteString((string?)value ?? ""); break;
            case 'o': w.WriteObjectPath((string?)value ?? "/"); break;
            case 'g': w.WriteSignature((string?)value ?? ""); break;
            case 'v':
                {
                    var v = (DbusVariant)value!;
                    w.WriteSignature(v.Signature);
                    int j = 0;
                    WriteValue(ref w, v.Signature, ref j, v.Value);
                    break;
                }
            case '(':
                {
                    w.WriteStructureStart();
                    var fields = (object?[])value!;
                    int f = 0;
                    while (sig[i] != ')') WriteValue(ref w, sig, ref i, fields[f++]);
                    i++;
                    break;
                }
            case 'a':
                {
                    if (sig[i] == 'y')
                    {
                        i++;
                        w.WriteArray((byte[])value!);
                        break;
                    }
                    if (sig[i] == '{')
                    {
                        int keyStart = i + 1;
                        int keyEnd = keyStart;
                        SkipType(sig, ref keyEnd);
                        int valueEnd = keyEnd;
                        SkipType(sig, ref valueEnd);
                        var d = w.WriteDictionaryStart();
                        foreach (var (key, val) in (DbusDict)value!)
                        {
                            w.WriteDictionaryEntryStart();
                            int k = keyStart;
                            WriteValue(ref w, sig, ref k, key);
                            int v = keyEnd;
                            WriteValue(ref w, sig, ref v, val);
                        }
                        w.WriteDictionaryEnd(d);
                        i = valueEnd + 1;
                        break;
                    }
                    int elemStart = i;
                    int elemEnd = i;
                    SkipType(sig, ref elemEnd);
                    var arr = w.WriteArrayStart(TypeOf(sig[elemStart]));
                    foreach (var item in (object?[])value!)
                    {
                        int k = elemStart;
                        WriteValue(ref w, sig, ref k, item);
                    }
                    w.WriteArrayEnd(arr);
                    i = elemEnd;
                    break;
                }
            default:
                throw new InvalidDataException(L.T($"Nieobsługiwany typ D-Bus '{c}'."));
        }
    }

    /// <summary>Treść odpowiedzi <c>ua{sv}</c>: kod i wyniki (<c>uris</c>, <c>choices</c>, <c>current_filter</c>).</summary>
    public static void WriteResult(ref MessageWriter w, ChooserResult r)
    {
        w.WriteUInt32(r.Response);
        WriteOptions(ref w, ResultOptions(r));
    }

    /// <summary>Wyniki okna jako słownik wariantów (ta sama ścieżka zapisu co przy przekazywaniu do gtk).</summary>
    public static Dictionary<string, DbusVariant> ResultOptions(ChooserResult r)
    {
        var d = new Dictionary<string, DbusVariant>(StringComparer.Ordinal);
        if (r.Response != ChooserResult.Success) return d;
        d["uris"] = new DbusVariant("as", r.Uris.Cast<object?>().ToArray());
        if (r.Choices.Count > 0)
            d["choices"] = new DbusVariant("a(ss)", r.Choices.Select(c => (object?)new object?[] { c.Id, c.Value }).ToArray());
        if (r.CurrentFilter is { } f)
            d["current_filter"] = new DbusVariant("(sa(us))", new object?[]
            {
                f.Name,
                f.Rules.Select(rule => (object?)new object?[] { rule.Kind, rule.Pattern }).ToArray(),
            });
        return d;
    }
}
