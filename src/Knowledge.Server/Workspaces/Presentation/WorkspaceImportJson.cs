using System.Text.Json;
using System.Text.Json.Serialization;
using Knowledge.Server.Workspaces.Features;

namespace Knowledge.Server.Workspaces.Presentation;

internal static class WorkspaceImportJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new CanonicalUuidConverter(), new UtcTimestampConverter() },
    };

    public static ValueTask<WorkspaceExportDocument?> ReadAsync(Stream stream, CancellationToken cancellationToken) =>
        JsonSerializer.DeserializeAsync<WorkspaceExportDocument>(stream, Options, cancellationToken);

    private sealed class CanonicalUuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || !reader.TryGetGuid(out var id) || id == Guid.Empty ||
                !string.Equals(reader.GetString(), id.ToString("D"), StringComparison.Ordinal))
            {
                throw new JsonException("A canonical lowercase, nonzero UUID is required.");
            }

            return id;
        }

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private sealed class UtcTimestampConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { Length: >= 20 and <= 28 } text ||
                text[10] != 'T' || !text.EndsWith('Z') || !reader.TryGetDateTime(out var timestamp))
            {
                throw new JsonException("An ISO 8601 UTC timestamp ending in Z is required.");
            }

            return timestamp;
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
