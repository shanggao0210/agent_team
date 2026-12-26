using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using AgentTeam.Core.Models;
using AgentTeam.Core.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AgentTeam.Api.Endpoints;

public sealed class RunnerAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, TaskOrchestratorService orchestrator)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.RouteValues["id"] is not string id ||
            !AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var auth) ||
            auth is not { Scheme: "Runner", Parameter: { } token } ||
            !await orchestrator.AuthenticateDeviceAsync(id, token, Context.RequestAborted))
            return AuthenticateResult.Fail("Invalid or inactive runner.");
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}

public static class RunnerEndpoints
{
    public static void MapRunnerEndpoints(this RouteGroupBuilder api)
    {
        // Management inherits the Entra owner policy; devices cannot call owner APIs.
        api.MapPost("/runners/invitations", async (PairRequest req, TaskOrchestratorService service,
            HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            try { return Results.Ok(await service.InviteDeviceAsync(req, ct)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        api.MapPost("/runners/{id}/manage", async (string id, ManageRequest req, TaskOrchestratorService service, CancellationToken ct) =>
        {
            var runtime = await service.ManageDeviceAsync(id, req.Action, req.Fingerprint, ct);
            return runtime is null ? Results.Conflict(new { error = "Device or invitation changed. Refresh and check its status." }) : Results.Ok(runtime);
        });

        api.MapPost("/runners/{id}/repositories", async (string id, RepositoryDecision decision,
            TaskOrchestratorService service, CancellationToken ct) =>
            await service.ReviewRepositoryAsync(id, decision, ct) ? Results.Ok() :
                Results.Conflict(new { error = "Checkout or runner state changed. Wait for active work to finish and refresh before reviewing." }));

        api.MapPost("/runs/{id}/approval", async (string id, ApprovalDecision decision,
            TaskOrchestratorService service, CancellationToken ct) =>
            await service.DecideApprovalAsync(id, decision, ct) ? Results.Ok() :
                Results.Conflict(new { error = "This approval is no longer pending. Refresh and check the run." }));

        api.MapPost("/runs/{id}/clarification", async (string id, ClarificationAnswer answer,
            TaskOrchestratorService service, CancellationToken ct) =>
            await service.AnswerClarificationAsync(id, answer, ct) ? Results.Ok() :
                Results.Conflict(new { error = "Answer must be 1-4000 characters and the question must still be pending. Refresh and check the run." }))
            .WithMetadata(new RequestSizeLimitAttribute(32768));

        // A one-use invitation is the only credential accepted before owner approval.
        api.MapPost("/runner/pair", async (RunnerProfile profile, HttpContext context, TaskOrchestratorService service, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var auth) ||
                auth is not { Scheme: "Pair", Parameter: { } code }) return Results.Unauthorized();
            var grant = await service.PairDeviceAsync(code, profile, ct);
            return grant is null ? Results.Unauthorized() : Results.Ok(grant);
        }).AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(65536));

        var devices = api.MapGroup("/runner/{id}").RequireAuthorization("DeviceOnly");
        devices.MapPost("/clarification", async (string id, ClarificationRequest request, TaskOrchestratorService service, CancellationToken ct) =>
        {
            var reply = await service.RequestClarificationAsync(id, request, ct);
            return reply is null ? Results.Conflict() : Results.Ok(reply);
        }).WithMetadata(new RequestSizeLimitAttribute(24576));
        devices.MapPost("/approval", async (string id, ActionRequest request, TaskOrchestratorService service, CancellationToken ct) =>
        {
            var reply = await service.RequestApprovalAsync(id, request, ct);
            return reply is null ? Results.Conflict() : Results.Ok(reply);
        }).WithMetadata(new RequestSizeLimitAttribute(8192));
        devices.MapPost("/pulse", async (string id, RunnerPulse pulse, TaskOrchestratorService service, CancellationToken ct) =>
        {
            var reply = await service.PulseAsync(id, pulse, ct);
            if (reply is null) return Results.Conflict();
            if (pulse.RequestWork && pulse.Active.Length == 0 && reply.Job is null && reply.Question is null)
                await service.WaitForWorkAsync(id, ct);
            return Results.Ok(reply);
        }).WithMetadata(new RequestSizeLimitAttribute(65536));
        devices.MapPost("/answer", (string id, RunnerAnswer answer, TaskOrchestratorService service) =>
            service.AcceptAnswer(id, answer) ? Results.Ok() : Results.Conflict())
            .WithMetadata(new RequestSizeLimitAttribute(65536));
        devices.MapPost("/progress", async (string id, RunnerBatch batch, TaskOrchestratorService service, CancellationToken ct) =>
        {
            var receipt = await service.ReportAsync(id, batch, ct);
            return receipt is null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new RequestSizeLimitAttribute(8 * 1024 * 1024));
    }

    public sealed record ManageRequest(string Action, string? Fingerprint);
}
