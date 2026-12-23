using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Explorer3000.Models;

// Plik zapisany przez nowszą wersję programu (cofnięcie wydania, dwie maszyny z jedną kopią): starsza wersja
// ma go otworzyć i nie zgubić tego, czego nie rozumie. Nieznane pola trzymają słowniki [JsonExtensionData],
// nieznane nazwy wyliczeń - te dwa konwertery.

/// <summary>Pozycja listy, która może pochodzić z nowszej wersji (wartość wyliczenia, której tu nie ma).</summary>
public interface IVersionedItem
{
    bool FromNewerVersion { get; }
}

/// <summary>Lista, w której pozycje z nowszej wersji są schowane przed programem, a przy zapisie wracają bez zmian.</summary>
public sealed class KeepingList<T> : List<T>
{
    public List<JsonElement> Hidden { get; } = new();

    /// <summary>Schowane pozycje przechodzą do kopii listy (klon hosta, ustawień).</summary>
    public static List<T> Copy(List<T> source, IEnumerable<T> items)
    {
        if (source is not KeepingList<T> { Hidden.Count: > 0 } kept) return items.ToList();
        var copy = new KeepingList<T>();
        copy.AddRange(items);
        copy.Hidden.AddRange(kept.Hidden);
        return copy;
    }
}

/// <summary>
/// Dla właściwości <c>List&lt;T&gt;</c>: pozycja z nieznaną wartością wyliczenia nie jest uruchamiana ani pokazywana
/// (nie wiadomo, co znaczy - np. tryb synchronizacji albo protokół), tylko czeka na program, który ją zna.
/// </summary>
public sealed class KeepNewerItems : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Inner<>).MakeGenericType(type.GetGenericArguments()))!;

    sealed class Inner<T> : JsonConverter<List<T>> where T : class, IVersionedItem
    {
        public override List<T> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
            var list = new KeepingList<T>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                using var doc = JsonDocument.ParseValue(ref reader);
                var item = doc.RootElement.Deserialize<T>(options);
                if (item is { FromNewerVersion: true }) list.Hidden.Add(doc.RootElement.Clone());
                else list.Add(item!); // null usuwa Normalize
            }
            return list;
        }

        public override void Write(Utf8JsonWriter writer, List<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value) JsonSerializer.Serialize(writer, item, options);
            if (value is KeepingList<T> kept)
                foreach (var element in kept.Hidden) element.WriteTo(writer);
            writer.WriteEndArray();
        }
    }
}

/// <summary>
/// Jak <see cref="JsonStringEnumConverter"/> (zapis nazwą), ale nieznana nazwa nie unieważnia całego pliku:
/// daje wartość spoza wyliczenia (-1), którą Normalize albo <see cref="KeepNewerItems"/> obsłuży.
/// </summary>
public sealed class LenientEnumConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsEnum;

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Inner<>).MakeGenericType(type))!;

    sealed class Inner<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.Number => (T)Enum.ToObject(typeof(T), reader.GetInt32()),
            JsonTokenType.String => Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var value) ? value : (T)Enum.ToObject(typeof(T), -1),
            _ => throw new JsonException(),
        };

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (Enum.IsDefined(value)) writer.WriteStringValue(value.ToString());
            else writer.WriteNumberValue(Convert.ToInt32(value));
        }
    }
}

/// <summary>
/// <c>null</c> w pliku (ręczna edycja, inna wersja programu) nie może wywrócić wczytywania: właściwość, która nie
/// dopuszcza null, zostaje z wartością domyślną, a z list znikają puste pozycje.
/// </summary>
public static class NullTolerantJson
{
    public static IJsonTypeInfoResolver Resolver() => new DefaultJsonTypeInfoResolver { Modifiers = { Apply } };

    static void Apply(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object) return;
        foreach (var property in type.Properties)
        {
            if (property.PropertyType.IsValueType || property.IsExtensionData || property.Set is not { } set) continue;
            bool nullable = property.IsSetNullable;
            property.Set = (target, value) =>
            {
                if (value is System.Collections.IList { IsFixedSize: false, IsReadOnly: false } list)
                    for (int i = list.Count - 1; i >= 0; i--)
                        if (list[i] == null) list.RemoveAt(i);
                if (value is System.Collections.IDictionary { IsReadOnly: false } map)
                    foreach (var key in map.Keys.Cast<object>().Where(k => map[k] == null).ToList())
                        map.Remove(key);
                if (value != null || nullable) set(target, value);
            };
        }
    }
}
