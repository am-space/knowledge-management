using Knowledge.Server;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Presentation;
using Knowledge.Server.Knowledge.Presentation.Mcp;
using Knowledge.Server.Workspaces.Presentation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options => options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ");

builder.Services.AddOpenApi();
builder.Services.AddPersistence(builder.Configuration, builder.Environment.ContentRootPath);
var localMcp = LocalMcpEndpoint.Configure(builder);
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddCheck<PersistenceHealthCheck>("persistence", tags: ["ready"]);

var app = builder.Build();

app.UseMiddleware<ArticleExceptionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("live"),
    ResponseWriter = HealthResponseWriter.WriteAsync,
});
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResponseWriter = HealthResponseWriter.WriteAsync,
});
app.MapArticleEndpoints();
app.MapWorkspaceEndpoints();
app.MapScopedArticleEndpoints();
if (localMcp)
{
    app.MapLocalMcp();
}

app.Run();

public partial class Program;
