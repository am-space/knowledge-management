using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class WorkspaceWriteTransaction
{
    public static async Task<IDbContextTransaction> BeginAsync(
        KnowledgeDbContext dbContext,
        Guid workspaceId,
        CancellationToken cancellationToken)
    {
        // SQLite's provider begins a non-deferred transaction, reserving its writer.
        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (dbContext.Database.IsNpgsql())
            {
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"""SELECT 1 FROM "Workspaces" WHERE "Id" = {workspaceId} FOR UPDATE""",
                    cancellationToken);
            }

            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
