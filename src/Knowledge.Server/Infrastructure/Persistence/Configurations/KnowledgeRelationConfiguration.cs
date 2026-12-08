using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Knowledge.Server.Infrastructure.Persistence.Configurations;

internal sealed class KnowledgeRelationConfiguration : IEntityTypeConfiguration<KnowledgeRelation>
{
    public void Configure(EntityTypeBuilder<KnowledgeRelation> builder)
    {
        builder.ToTable("KnowledgeRelations", table =>
        {
            table.HasCheckConstraint("CK_KnowledgeRelations_DistinctEndpoints", """
                "SourceNodeId" <> "TargetNodeId"
                """);
            table.HasCheckConstraint("CK_KnowledgeRelations_SupportedType", """
                "Type" IN ('relates_to', 'depends_on', 'supersedes')
                """);
            table.HasCheckConstraint("CK_KnowledgeRelations_SymmetricOrder", """
                "Type" <> 'relates_to' OR "SourceNodeId" < "TargetNodeId"
                """);
            table.HasCheckConstraint("CK_KnowledgeRelations_RemovalProvenance", """
                ("RemovedAt" IS NULL) = ("RemovedBy" IS NULL)
                """);
        });

        builder.HasKey(relation => relation.Id);
        builder.Property(relation => relation.Type).HasMaxLength(30).IsRequired();
        builder.Property(relation => relation.RemovedAt).IsConcurrencyToken();
        builder.Property(relation => relation.WorkspaceId).IsConcurrencyToken()
            .Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(relation => relation.SourceNodeId).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(relation => relation.TargetNodeId).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(relation => relation.Type).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(relation => relation.CreatedAt).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(relation => relation.CreatedBy).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);

        builder.HasOne<KnowledgeNode>().WithMany()
            .HasForeignKey(relation => new { relation.WorkspaceId, relation.SourceNodeId })
            .HasPrincipalKey(node => new { node.WorkspaceId, node.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<KnowledgeNode>().WithMany()
            .HasForeignKey(relation => new { relation.WorkspaceId, relation.TargetNodeId })
            .HasPrincipalKey(node => new { node.WorkspaceId, node.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(relation => relation.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(relation => relation.RemovedBy).OnDelete(DeleteBehavior.Restrict);

        const string live = """
            "RemovedAt" IS NULL
            """;
        builder.HasIndex(relation => new { relation.WorkspaceId, relation.SourceNodeId, relation.Type, relation.TargetNodeId })
            .IsUnique().HasFilter(live);
        builder.HasIndex(relation => new { relation.WorkspaceId, relation.SourceNodeId, relation.CreatedAt, relation.Id })
            .HasFilter(live);
        builder.HasIndex(relation => new { relation.WorkspaceId, relation.TargetNodeId, relation.CreatedAt, relation.Id })
            .HasFilter(live);
    }
}
