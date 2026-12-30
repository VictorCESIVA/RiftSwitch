using System.Text.Json;
using System.Text.Json.Serialization;

namespace RiftSwitch.Models;

/// <summary>Shared account format for local storage and the contents of portable backups.</summary>
internal static class AccountJson
{
    private static readonly JsonSerializerOptions Defaults = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static JsonSerializerOptions Options { get; } = new(Defaults)
    {
        Converters = { new RankCacheConverter() }
    };

    private sealed class RankCacheConverter : JsonConverter<RankSnapshot>
    {
        private static readonly JsonSerializerOptions RankOptions = new(Defaults)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        };

        public override RankSnapshot? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            // Consume exactly one complete value. Broken JSON still requires file recovery.
            var value = JsonElement.ParseValue(ref reader);
            try
            {
                return value.Deserialize<RankSnapshot>(RankOptions);
            }
            catch (JsonException)
            {
                // A stale provider name or unreadable rank can be refreshed independently.
                return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, RankSnapshot value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, RankOptions);
    }
}
