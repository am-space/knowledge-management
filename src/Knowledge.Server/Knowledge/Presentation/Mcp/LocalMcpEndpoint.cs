using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Server.Infrastructure.Persistence;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Knowledge.Server.Knowledge.Presentation.Mcp;

internal sealed record LocalMcpWorkspace(Guid? Id);

internal static class LocalMcpEndpoint
{
    public static bool Configure(WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration.GetSection("LocalMcp");
        if (!configuration.GetValue<bool>("Enabled"))
        {
            return false;
        }

        var provider = builder.Configuration.GetValue("Persistence:Provider", nameof(PersistenceProvider.Sqlite));
        if (PersistenceOptions.ParseProvider(provider) != PersistenceProvider.Sqlite)
        {
            throw new InvalidOperationException("Local MCP requires the SQLite persistence profile.");
        }

        Guid? workspaceId = null;
        if (configuration["WorkspaceId"] is { } configuredId)
        {
            if (!ArticleEndpoints.TryParseCanonicalId(configuredId, out var id) || id == Guid.Empty)
            {
                throw new InvalidOperationException("LocalMcp:WorkspaceId must be a non-empty canonical lowercase hyphenated UUID.");
            }

            workspaceId = id;
        }

        // MCP diagnostic exceptions can include client input. The adapter logs failures without payloads.
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.None);
        builder.Services.AddSingleton(new LocalMcpWorkspace(workspaceId));
        builder.Services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation { Name = "knowledge-management", Version = "1.0.0" };
            })
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<ArticleTools>(McpToolResults.SerializerOptions)
            .WithRequestFilters(filters => filters.AddCallToolFilter(next => (context, cancellationToken) =>
            {
                if (context.MatchedPrimitive is McpServerTool tool &&
                    context.Params?.Arguments is { } arguments &&
                    tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties) &&
                    arguments.Keys.Any(name => !properties.TryGetProperty(name, out _)))
                {
                    return ValueTask.FromResult(McpToolResults.Validation(
                        "arguments", "An unsupported tool argument was supplied."));
                }

                return next(context, cancellationToken);
            }));

        return true;
    }

    public static void MapLocalMcp(this IEndpointRouteBuilder endpoints)
    {
        // Publish the same argument restrictions enforced by the call filter.
        foreach (var tool in endpoints.ServiceProvider.GetServices<McpServerTool>())
        {
            var schema = JsonObject.Create(tool.ProtocolTool.InputSchema)!;
            schema["additionalProperties"] = false;
            tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }

        endpoints.MapMcp("/mcp").Add(endpoint =>
        {
            var handleMcpRequest = endpoint.RequestDelegate!;
            endpoint.RequestDelegate = context =>
            {
                var host = context.Request.Host.Host;
                if (!IsLoopback(context.Connection.RemoteIpAddress) ||
                    !IsLoopback(context.Connection.LocalIpAddress) ||
                    !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host is "127.0.0.1" or "[::1]") ||
                    context.Request.Headers.ContainsKey("Origin"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                return handleMcpRequest(context);
            };
        });
    }

    private static bool IsLoopback(IPAddress? address) =>
        address is not null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}
