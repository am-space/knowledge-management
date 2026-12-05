using Knowledge.Server.Workspaces.Features;
using Knowledge.Server.Workspaces.Presentation;

namespace Knowledge.Server.Knowledge.Presentation;

public sealed class ArticleExceptionMiddleware(
    RequestDelegate next,
    ILogger<ArticleExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, IWorkspaceContext workspaceContext)
    {
        var isWorkspaceRequest = context.Request.Path.StartsWithSegments("/api/workspaces");
        try
        {
            if (context.Request.Path.StartsWithSegments("/api/articles"))
            {
                _ = workspaceContext.WorkspaceId;
                _ = workspaceContext.ActorId;
            }

            await next(context);

            // In Production, endpoint binding can return a bare 400 without throwing.
            if (isWorkspaceRequest && context.Response is
                { StatusCode: StatusCodes.Status400BadRequest, HasStarted: false, ContentType: null, ContentLength: null })
            {
                await ArticleProblems.InvalidRequest(context).ExecuteAsync(context);
            }
        }
        catch (WorkspaceAccessDeniedException exception)
        {
            if (context.Response.HasStarted)
            {
                throw;
            }

            var result = isWorkspaceRequest
                ? WorkspaceProblems.AccessDenied(context, exception.MissingTrustedActor)
                : ArticleProblems.WorkspaceAccessDenied(context);
            await result.ExecuteAsync(context);
        }
        catch (BadHttpRequestException exception)
        {
            logger.LogInformation(
                "The API request body could not be read. TraceId: {TraceId}; ErrorType: {ErrorType}.",
                context.TraceIdentifier,
                exception.GetType().Name);
            if (context.Response.HasStarted)
            {
                throw;
            }

            await ArticleProblems.InvalidRequest(context).ExecuteAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Provider and parser exception messages can contain private content.
            logger.LogError(
                "An unexpected error occurred while processing an API request. TraceId: {TraceId}; ErrorType: {ErrorType}.",
                context.TraceIdentifier,
                exception.GetType().Name);
            if (context.Response.HasStarted)
            {
                throw;
            }

            await ArticleProblems.Unexpected(context).ExecuteAsync(context);
        }
    }
}
