using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;

namespace AgentTeam.Api.Endpoints;

public static class ScheduleEndpoints
{
    // Legacy Windows schedules use system zone IDs; Intl.DateTimeFormat needs IANA names.
    internal static ScheduleRecord ForBrowser(this ScheduleRecord schedule)
    {
        var zone = schedule.Timezone == "Local" ? TimeZoneInfo.Local.Id : schedule.Timezone;
        if (zone != "UTC" && TimeZoneInfo.TryConvertWindowsIdToIanaId(zone, out var iana)) zone = iana;
        return zone == schedule.Timezone ? schedule : schedule with { Timezone = zone };
    }

    public static RouteGroupBuilder MapScheduleEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/schedules");

        group.MapGet("/", async (IDataStore store, CancellationToken ct) =>
            Results.Ok((await store.GetSchedulesAsync(ct)).Select(ForBrowser)));

        group.MapPost("/", async (CreateScheduleRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            try
            {
                var created = await orchestrator.CreateScheduleAsync(req, ct);
                return Results.Created($"/api/schedules/{created.Id}", created.ForBrowser());
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPut("/{id}", async (string id, CreateScheduleRequest req, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            try
            {
                var updated = await orchestrator.UpdateScheduleAsync(id, req, ct);
                return updated is null ? Results.NotFound(new { error = "Schedule no longer exists." }) : Results.Ok(updated.ForBrowser());
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPost("/{id}/toggle", async (string id, TaskOrchestratorService orchestrator, CancellationToken ct) =>
        {
            var updated = await orchestrator.ToggleScheduleAsync(id, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated.ForBrowser());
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
