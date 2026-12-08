using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;

namespace Knowledge.Server.Knowledge.Presentation.Mcp;

internal static class McpToolResults
{
    public static JsonSerializerOptions SerializerOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static CallToolResult Success<T>(T value) => Result(value, isError: false);

    public static CallToolResult Validation(string field, string message) =>
        Validation(new Dictionary<string, string[]> { [field] = [message] });

    public static CallToolResult Validation(IReadOnlyDictionary<string, string[]> errors) =>
        Result(new { type = "urn:knowledge:problem:validation", title = "One or more validation errors occurred.", errors }, isError: true);

    public static CallToolResult RevisionConflict(int currentRevisionVersion) =>
        Result(new
        {
            type = "urn:knowledge:problem:revision-conflict",
            title = "The Article has been updated since it was read.",
            currentRevisionVersion,
        }, isError: true);

    public static CallToolResult RelationConflict(string reason) =>
        Result(new
        {
            type = "urn:knowledge:problem:relation-conflict",
            title = "The Article relation conflicts with the live graph.",
            reason,
        }, isError: true);

    public static CallToolResult Error(string problem, string title) =>
        Result(new { type = $"urn:knowledge:problem:{problem}", title }, isError: true);

    private static CallToolResult Result<T>(T value, bool isError)
    {
        var json = JsonSerializer.SerializeToElement(value, SerializerOptions);
        return new CallToolResult
        {
            IsError = isError,
            StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }],
        };
    }
}
