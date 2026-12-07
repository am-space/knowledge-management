using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Knowledge.Server.Infrastructure.Persistence.Configurations;

public sealed class ArticleStructureChangeConfiguration : IEntityTypeConfiguration<ArticleStructureChange>
{
    public void Configure(EntityTypeBuilder<ArticleStructureChange> builder)
    {
        builder.ToTable("ArticleStructureChanges", table =>
            table.HasCheckConstraint("CK_ArticleStructureChanges_VersionSequence",
                "\"PreviousVersion\" >= 1 AND \"Version\" = \"PreviousVersion\" + 1"));
        builder.HasKey(change => new { change.WorkspaceId, change.NodeId, change.Version });
        builder.Property(change => change.Operation).HasMaxLength(30);
        builder.Property(change => change.PreviousStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(change => change.Status).HasConversion<string>().HasMaxLength(30);
        builder.HasOne<KnowledgeNode>()
            .WithMany()
            .HasForeignKey(change => new { change.WorkspaceId, change.NodeId })
            .HasPrincipalKey(node => new { node.WorkspaceId, node.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<KnowledgeNode>()
            .WithMany()
            .HasForeignKey(change => new { change.WorkspaceId, change.PreviousParentId })
            .HasPrincipalKey(node => new { node.WorkspaceId, node.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<KnowledgeNode>()
            .WithMany()
            .HasForeignKey(change => new { change.WorkspaceId, change.ParentId })
            .HasPrincipalKey(node => new { node.WorkspaceId, node.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(change => change.ActorId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
