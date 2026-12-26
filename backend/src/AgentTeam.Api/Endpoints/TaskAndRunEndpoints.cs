using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;

namespace AgentTeam.Api.Endpoints;

public static class TaskAndRunEndpoints
{
    public sealed record ClarifiedRetry(string Answer);

    public static RouteGroupBuilder MapTaskAndRunEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/tasks", async (CreateTaskRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var result = await orchestrator.StartTaskAsync(req, ct);
            return result.Ok ? Results.Created($"/api/runs/{result.Run!.Id}", result) : Results.BadRequest(result);
        });

        var runs = api.MapGroup("/runs");

        runs.MapGet("/", async (IDataStore store, CancellationToken ct) =>
            Results.Ok(await store.GetRunsAsync(ct)));

        runs.MapGet("/{id}", async (string id, IDataStore store, CancellationToken ct) =>
        {
            var run = await store.GetRunAsync(id, ct);
            return run is null ? Results.NotFound() : Results.Ok(run);
        });

        runs.MapPost("/{id}/cancel", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var result = await orchestrator.CancelRunAsync(id, ct);
            return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
        });

        runs.MapPost("/{id}/retry", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var result = await orchestrator.RetryRunAsync(id, ct);
            return result.Ok ? Results.Created($"/api/runs/{result.Run!.Id}", result) : Results.BadRequest(result);
        });

        runs.MapPost("/{id}/clarify-and-retry", async (string id, ClarifiedRetry request, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var result = await orchestrator.RetryRunAsync(id, ct, request.Answer ?? "");
            return result.Ok ? Results.Created($"/api/runs/{result.Run!.Id}", result) : Results.BadRequest(result);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(32768));

        runs.MapPut("/{id}/rating", async (string id, RateRunRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.RateRunAsync(id, req, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        runs.MapPut("/{id}/standup/{item}/read", async (string id, string item, string? update, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            try
            {
                return await orchestrator.MarkStandupReadAsync(id, item, update, ct)
                    ? Results.NoContent()
                    : Results.NotFound(new { error = "Run no longer exists." });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        runs.MapGet("/{id}/artifacts/{artifactId}/download", async (
            string id,
            string artifactId,
            TaskOrchestratorService orchestrator,
            CancellationToken ct) =>
        {
            var (meta, bytes) = await orchestrator.DownloadArtifactAsync(id, artifactId, ct);
            if (meta is null || bytes is null) return Results.NotFound();
            return Results.File(bytes, meta.MimeType, meta.Name);
        });

        return api;
    }
}
