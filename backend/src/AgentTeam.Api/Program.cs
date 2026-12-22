using System.Text.Json;
using System.Text.Json.Serialization;
using AgentTeam.Api;
using AgentTeam.Api.Endpoints;
using AgentTeam.Core.Options;
using AgentTeam.Core.Services;
using AgentTeam.Infrastructure.Azure.Database;

if (args is ["--initialize-database"])
{
    await AzurePostgresBootstrap.RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});

var hosted = builder.Environment.IsEnvironment("Hosted") ||
    !string.IsNullOrWhiteSpace(builder.Configuration["CONTAINER_APP_NAME"]);
if (hosted)
{
    builder.Services.AddHostedAccess(builder.Configuration);
    builder.Services.AddOptions<RunnerOptions>()
        .Validate(options => options.ExecutionMode == RunnerExecutionMode.HostedSimulation,
            "Hosted mode requires HostedSimulation; the Local PC adapter runs on the API machine.")
        .ValidateOnStart();
    builder.Services.AddApplicationInsightsTelemetry();
}
else
{
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
}

// Switch cleanly between Local and Azure implementations via appsettings / environment variables
builder.Services.AddConfiguredResourceProviders(builder.Configuration);

// Core orchestration & durable scheduler
builder.Services.AddSingleton<TaskOrchestratorService>();
builder.Services.AddHostedService<SchedulerBackgroundService>();

var app = builder.Build();

// Initialize active data store (Local SQLite or Azure PostgreSQL) & seed first-boot demo data if empty
var orchestrator = app.Services.GetRequiredService<TaskOrchestratorService>();
await orchestrator.InitializeAndSeedAsync();

app.UseCors();
if (hosted)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

var api = app.MapGroup("/api");
api.MapWorkspaceEndpoints();
api.MapAgentEndpoints();
api.MapTaskAndRunEndpoints();
api.MapScheduleEndpoints();
api.MapRuntimeEndpoints();
if (hosted) api.MapRunnerEndpoints();

app.Run();

public partial class Program { }

