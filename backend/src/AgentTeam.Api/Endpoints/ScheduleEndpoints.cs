using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;

namespace AgentTeam.Api.Endpoints;

public static class ScheduleEndpoints
{
    public static RouteGroupBuilder MapScheduleEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/schedules");

        group.MapGet("/", async (IDataStore store, CancellationToken ct) =>
            Results.Ok(await store.GetSchedulesAsync(ct)));

        group.MapPost("/", async (CreateScheduleRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Objective))
                return Results.BadRequest(new { error = "Schedule name and objective are required." });

            try
            {
                var created = await orchestrator.CreateScheduleAsync(req, ct);
                return Results.Created($"/api/schedules/{created.Id}", created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPost("/{id}/toggle", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.ToggleScheduleAsync(id, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapDelete("/{id}", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            await orchestrator.DeleteScheduleAsync(id, ct);
            return Results.NoContent();
        });

        group.MapPost("/{id}/trigger", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var result = await orchestrator.TriggerScheduleNowAsync(id, ct);
            return result.Ok ? Results.Created($"/api/runs/{result.Run!.Id}", result) : Results.BadRequest(result);
        });

        return api;
    }
}
