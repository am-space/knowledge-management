using Knowledge.Server.Workspaces.Features;

namespace Knowledge.Server.Workspaces.Presentation;

internal static class WorkspaceProblems
{
    public static IResult AccessDenied(HttpContext context, bool missingTrustedActor) => Results.Problem(
        type: "urn:knowledge:problem:workspace-access-denied",
        title: missingTrustedActor ? "A trusted actor is required." : "Workspace access denied.",
        statusCode: StatusCodes.Status403Forbidden,
        extensions: Extensions(context));

    public static IResult NotFound(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:workspace-not-found",
        title: "Workspace not found.",
        statusCode: StatusCodes.Status404NotFound,
        extensions: Extensions(context));

    public static IResult ImportDestinationNotEmpty(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:workspace-import-destination-not-empty",
        title: "The import destination already contains Articles.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: Extensions(context));

    public static IResult IncompleteExport(HttpContext context, WorkspaceExportFailure failure)
    {
        var detail = failure.Reason switch
        {
            WorkspaceExportFailureReason.MissingCurrentRevision => "An Article is missing its current revision.",
            WorkspaceExportFailureReason.InvalidRevisionSequence =>
                "An Article's revisions must start at version 1, advance by one, and end at its current revision.",
            WorkspaceExportFailureReason.MissingHierarchyReference =>
                "An Article's hierarchy or structure history references a node outside the export.",
            _ => throw new InvalidOperationException($"Unknown workspace export failure '{failure.Reason}'."),
        };
        var extensions = Extensions(context);
        extensions["articleId"] = failure.ArticleId;
        return Results.Problem(
            type: "urn:knowledge:problem:workspace-export-incomplete",
            title: "The workspace export is incomplete.",
            statusCode: StatusCodes.Status409Conflict,
            detail: detail,
            extensions: extensions);
    }

    private static Dictionary<string, object?> Extensions(HttpContext context) => new(StringComparer.Ordinal)
    {
        ["traceId"] = context.TraceIdentifier,
    };
}
