using System.Text.Json;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;

namespace AgentTeam.Api.Endpoints;

public static class WorkspaceEndpoints
{
    private static WorkspaceSnapshot ForBrowser(WorkspaceSnapshot snapshot) =>
        snapshot with { Schedules = snapshot.Schedules.ConvertAll(schedule => schedule.ForBrowser()) };

    public static RouteGroupBuilder MapWorkspaceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/health", (TaskOrchestratorService orchestrator) =>
            Results.Ok(new
            {
                status = "healthy",
                timestamp = DateTimeOffset.UtcNow.ToString("O"),
                providers = orchestrator.GetProviderStatus()
            }));

        api.MapGet("/providers", (TaskOrchestratorService orchestrator) =>
            Results.Ok(orchestrator.GetProviderStatus()));

        api.MapGet("/state", async (TaskOrchestratorService orchestrator, CancellationToken ct) =>
            Results.Ok(ForBrowser(await orchestrator.GetSnapshotAsync(ct))));

        api.MapPost("/reset", async (bool? seedDemo, TaskOrchestratorService orchestrator, CancellationToken ct) =>
            Results.Ok(ForBrowser(await orchestrator.ResetWorkspaceAsync(seedDemo == true, ct))));

        // Server-Sent Events (SSE) live stream backed by IEventBus (Local Channel or Azure Service Bus)
        api.MapGet("/events/stream", async (HttpContext http, IEventBus eventBus, CancellationToken ct) =>
        {
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers.Connection = "keep-alive";

            await http.Response.WriteAsync("event: connected\ndata: {\"ok\":true}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);

            await foreach (var notification in eventBus.SubscribeAsync(ct))
            {
                var json = JsonSerializer.Serialize(notification, DomainJson.Options);
                await http.Response.WriteAsync($"event: {notification.Kind}\ndata: {json}\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }
        });

        return api;
    }
}
