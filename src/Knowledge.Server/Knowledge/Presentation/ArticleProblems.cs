namespace Knowledge.Server.Knowledge.Presentation;

internal static class ArticleProblems
{
    private const string ValidationType = "urn:knowledge:problem:validation";

    public static IResult Validation(
        HttpContext context,
        IReadOnlyDictionary<string, string[]> errors) =>
        Results.Problem(
            type: ValidationType,
            title: "One or more validation errors occurred.",
            statusCode: StatusCodes.Status400BadRequest,
            extensions: Extensions(context, ("errors", errors)));

    public static IResult InvalidRequest(HttpContext context) => Validation(
        context,
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["request"] = ["The request body is invalid."],
        });

    public static IResult NotFound(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:article-not-found",
        title: "Article not found.",
        statusCode: StatusCodes.Status404NotFound,
        extensions: Extensions(context));

    public static IResult RevisionNotFound(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:revision-not-found",
        title: "Article revision not found.",
        statusCode: StatusCodes.Status404NotFound,
        extensions: Extensions(context));

    public static IResult RevisionConflict(HttpContext context, int currentRevisionVersion) =>
        Results.Problem(
            type: "urn:knowledge:problem:revision-conflict",
            title: "The Article has been updated since it was read.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: Extensions(
                context,
                ("currentRevisionVersion", currentRevisionVersion)));

    public static IResult WorkspaceAccessDenied(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:workspace-access-denied",
        title: "The active workspace could not be resolved.",
        statusCode: StatusCodes.Status403Forbidden,
        extensions: Extensions(context));

    public static IResult StructureConflict(HttpContext context, int currentStructureVersion) =>
        Results.Problem(
            type: "urn:knowledge:problem:structure-conflict",
            title: "The Article structure has changed since it was read.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: Extensions(context, ("currentStructureVersion", currentStructureVersion)));

    public static IResult HierarchyConflict(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:hierarchy-conflict",
        title: "The move would leave the Article without a valid path to a root.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: Extensions(context));

    public static IResult Archived(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:article-archived",
        title: "The operation is blocked by an archived Article.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: Extensions(context));

    public static IResult RelationNotFound(HttpContext context) => Results.Problem(
        type: "urn:knowledge:problem:relation-not-found",
        title: "Article relation not found.",
        statusCode: StatusCodes.Status404NotFound,
        extensions: Extensions(context));

    public static IResult RelationConflict(HttpContext context, string reason) => Results.Problem(
        type: "urn:knowledge:problem:relation-conflict",
        title: "The Article relation conflicts with the live graph.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: Extensions(context, ("reason", reason)));

    public static IResult Unexpected(HttpContext context) => Results.Problem(
        title: "An unexpected error occurred.",
        statusCode: StatusCodes.Status500InternalServerError,
        extensions: Extensions(context));

    private static Dictionary<string, object?> Extensions(
        HttpContext context,
        params (string Name, object? Value)[] values)
    {
        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["traceId"] = context.TraceIdentifier,
        };

        foreach (var (name, value) in values)
        {
            extensions[name] = value;
        }

        return extensions;
    }
}
