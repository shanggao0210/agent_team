using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;

namespace AgentTeam.Api.Endpoints;

public static class RuntimeEndpoints
{
    public static RouteGroupBuilder MapRuntimeEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/runtimes");

        group.MapGet("/", async (IDataStore store, CancellationToken ct) =>
            Results.Ok(await store.GetRuntimesAsync(ct)));

        group.MapPost("/local", async (RegisterLocalRunnerRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.BadRequest(new { error = "Runner name is required." });

            var created = await orchestrator.RegisterLocalRunnerAsync(req, ct);
            return Results.Created($"/api/runtimes/{created.Id}", created);
        });

        group.MapPatch("/{id}/connectivity", async (
            string id,
            SetRuntimeConnectivityRequest req,
            TaskOrchestratorService orchestrator,
            CancellationToken ct) =>
        {
            var updated = await orchestrator.SetRuntimeConnectivityAsync(id, req.Connectivity, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        return api;
    }
}
