// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Setzerei.Client;

/// <summary>JSON der Schnittstelle: Namen in camelCase; Unbekanntes in Antworten stört nicht, damit ein neuerer Server alte Programme nicht bricht.</summary>
internal static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new EnumNames() },
    };
}

/// <summary>Aufzählungen als camelCase-Text. Ein Wert, den dieses Paket noch nicht kennt, wird zum ersten Eintrag <c>Unknown</c>.</summary>
internal sealed class EnumNames : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) => (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(typeToConvert))!;

    /// <summary>Name in der Schnittstelle.</summary>
    public static string Of<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private sealed class Converter<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly ConcurrentDictionary<string, T> Values = new(Enum.GetValues<T>().Select(v => KeyValuePair.Create(Of(v), v)));

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value) ? value : default;

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Of(value));
    }
}
