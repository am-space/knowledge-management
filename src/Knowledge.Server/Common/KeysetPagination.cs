using System.Text.Json;

namespace Knowledge.Server.Common;

internal static class KeysetPagination
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 100;
    public const int MaximumCursorLength = 2048;

    private static readonly JsonSerializerOptions CursorJsonOptions = new()
    {
        RespectRequiredConstructorParameters = true,
    };

    public static string Encode<T>(T state) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state, CursorJsonOptions))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static T? Decode<T>(string cursor) where T : class
    {
        if (cursor.Length is 0 or > MaximumCursorLength ||
            cursor.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and '_'))
        {
            return null;
        }

        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');
            return JsonSerializer.Deserialize<T>(Convert.FromBase64String(base64), CursorJsonOptions);
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }
}
