using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;

namespace AgentTeam.Api.Endpoints;

public static class AgentEndpoints
{
    public static RouteGroupBuilder MapAgentEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/agents");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapGet("/", async (IDataStore store, CancellationToken ct) =>
            Results.Ok(await store.GetAgentsAsync(ct)));

        group.MapGet("/{id}", async (string id, IDataStore store, CancellationToken ct) =>
        {
            var agent = await store.GetAgentAsync(id, ct);
            return agent is null ? Results.NotFound() : Results.Ok(agent);
        });

        group.MapPost("/", async (CreateAgentRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.BadRequest(new { error = "Agent name is required." });

            var created = await orchestrator.CreateAgentAsync(req, ct);
            return Results.Created($"/api/agents/{created.Id}", created);
        });

        group.MapPut("/{id}", async (string id, UpdateAgentRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.UpdateAgentAsync(id, req, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapPost("/{id}/rollback", async (string id, RollbackVersionRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.RollbackAgentVersionAsync(id, req.TargetVersion, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapPost("/{id}/duplicate", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var clone = await orchestrator.DuplicateAgentAsync(id, ct);
            return clone is null ? Results.NotFound() : Results.Created($"/api/agents/{clone.Id}", clone);
        });

        group.MapPatch("/{id}/lifecycle", async (string id, SetLifecycleRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.SetAgentLifecycleAsync(id, req.Lifecycle, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapPost("/{id}/coaching-notes", async (string id, AddCoachingNoteRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.AddCoachingNoteAsync(id, req, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapPost("/test", async (TestAgentConfigRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
            Results.Ok(await orchestrator.TestAgentConfigAsync(req, ct)));

        return api;
    }
}
