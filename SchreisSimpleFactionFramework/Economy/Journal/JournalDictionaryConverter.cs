using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactionFramework.EconomyJournal;

// System.Text.Json otherwise reconstructs ImmutableSortedDictionary with the
// culture-sensitive default string comparer. Exact archived commit hashes must
// survive decoding/re-encoding, including tags containing '-' and '_'.
internal sealed class JournalDictionaryConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableSortedDictionary<,>)
        && type.GetGenericArguments()[0] == typeof(string);
    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
        => (JsonConverter)Activator.CreateInstance(typeof(OrdinalMap<>).MakeGenericType(type.GetGenericArguments()[1]), nonPublic: true)!;
    private sealed class OrdinalMap<T> : JsonConverter<ImmutableSortedDictionary<string, T>>
    {
        public override ImmutableSortedDictionary<string, T> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected an ordinal dictionary.");
            var result = ImmutableSortedDictionary.CreateBuilder<string, T>(StringComparer.Ordinal);
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) return result.ToImmutable();
                if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException("Invalid dictionary property.");
                string key = reader.GetString()!;
                if (!reader.Read()) throw new JsonException("Missing dictionary value.");
                var value = JsonSerializer.Deserialize<T>(ref reader, options)!;
                if (!result.TryAdd(key, value)) throw new JsonException("Duplicate dictionary property.");
            }
            throw new JsonException("Incomplete dictionary.");
        }
        public override void Write(Utf8JsonWriter writer, ImmutableSortedDictionary<string, T> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            IEnumerable<KeyValuePair<string, T>> entries = value.KeyComparer.Equals(StringComparer.Ordinal) ? value : value.OrderBy(p => p.Key, StringComparer.Ordinal);
            foreach (var pair in entries) { writer.WritePropertyName(pair.Key); JsonSerializer.Serialize(writer, pair.Value, options); }
            writer.WriteEndObject();
        }
    }
}
