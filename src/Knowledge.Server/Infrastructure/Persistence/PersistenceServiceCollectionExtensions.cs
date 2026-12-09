using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Search.Features;
using Knowledge.Server.Workspaces.Features;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Knowledge.Server.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRootPath)
    {
        services.AddOptions<PersistenceOptions>()
            .Bind(configuration.GetSection(PersistenceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddDbContext<SqliteKnowledgeDbContext>((serviceProvider, dbOptions) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<PersistenceOptions>>().Value;
            dbOptions.UseSqlite(
                ResolveSqlitePath(options.SqliteConnectionString, contentRootPath));
            ConfigurePrivateDiagnostics(dbOptions);
        });
        services.AddDbContext<PostgreSqlKnowledgeDbContext>((serviceProvider, dbOptions) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<PersistenceOptions>>().Value;
            dbOptions.UseNpgsql(options.PostgreSqlConnectionString);
            ConfigurePrivateDiagnostics(dbOptions);
        });
        services.AddScoped<KnowledgeDbContext>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<PersistenceOptions>>().Value;
            return options.ParseProvider() == PersistenceProvider.Sqlite
                ? serviceProvider.GetRequiredService<SqliteKnowledgeDbContext>()
                : serviceProvider.GetRequiredService<PostgreSqlKnowledgeDbContext>();
        });
        services.AddScoped<ArticleService>();
        services.AddScoped<ArticleHierarchyService>();
        services.AddScoped<ArticleRelationService>();
        services.AddScoped<ArticleSearchService>();
        services.AddScoped<WorkspaceService>();
        services.AddScoped<WorkspaceImportService>();
        services.AddSingleton(TimeProvider.System);

        var providerName = configuration[$"{PersistenceOptions.SectionName}:Provider"]
            ?? nameof(PersistenceProvider.Sqlite);
        if (PersistenceOptions.ParseProvider(providerName) == PersistenceProvider.Sqlite)
        {
            services.AddOptions<LocalWorkspaceOptions>()
                .Bind(configuration.GetSection(LocalWorkspaceOptions.SectionName))
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddScoped<LocalWorkspaceContext>();
            services.AddScoped<IWorkspaceContext>(provider => provider.GetRequiredService<LocalWorkspaceContext>());
            services.AddScoped<ITrustedActorContext>(provider => provider.GetRequiredService<LocalWorkspaceContext>());
            services.AddHostedService<LocalWorkspaceInitializer>();
        }
        else
        {
            services.AddScoped<UnavailableWorkspaceContext>();
            services.AddScoped<IWorkspaceContext>(provider => provider.GetRequiredService<UnavailableWorkspaceContext>());
            services.AddScoped<ITrustedActorContext>(provider => provider.GetRequiredService<UnavailableWorkspaceContext>());
        }

        return services;
    }

    private static void ConfigurePrivateDiagnostics(DbContextOptionsBuilder options)
    {
        // These EF events include raw provider exceptions, which can contain stored content.
        // The Article boundary emits an error type and trace ID instead. Parameter values stay hidden.
        options.EnableSensitiveDataLogging(false)
            .ConfigureWarnings(warnings => warnings.Ignore(
                CoreEventId.SaveChangesFailed,
                CoreEventId.QueryIterationFailed));
    }

    private static string ResolveSqlitePath(string connectionString, string contentRootPath)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString)
        {
            ForeignKeys = true,
            Pooling = true,
            DefaultTimeout = 30,
        };

        if (!string.IsNullOrWhiteSpace(builder.DataSource) && !Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = Path.GetFullPath(builder.DataSource, contentRootPath);
        }

        var directory = Path.GetDirectoryName(builder.DataSource);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return builder.ConnectionString;
    }
}
