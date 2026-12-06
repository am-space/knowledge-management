# Knowledge.Server

The .NET 10 ASP.NET Core host exposes `/health/live`, `/health/ready`, Article create/read/update,
personal workspace create/list/get/rename HTTP operations, and development OpenAPI metadata. SQLite is the default persistence profile; select PostgreSQL with
`Persistence__Provider=PostgreSql` and provide `Persistence__PostgreSqlConnectionString`.

```bash
dotnet run --project src/Knowledge.Server --urls http://localhost:5080
```

`Knowledge/` implements Article domain behavior, application services, HTTP presentation, and
the opt-in [local MCP endpoint](../../docs/mcp.md).
`Search/` implements workspace-scoped Article search over current titles and Markdown.
`Workspaces/` implements local identity, workspace bootstrap, and owner-authorized workspace operations. Shared persistence and generated
provider migrations live under `Infrastructure/Persistence/`. Remaining module and infrastructure
README directories describe planned boundaries, not executable capabilities.

See [Article contracts](../../docs/knowledge-contracts.md) and
[architecture](../../docs/architecture.md) for current behavior and deferred scope.
