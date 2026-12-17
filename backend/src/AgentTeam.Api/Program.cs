using System.Text.Json;
using System.Text.Json.Serialization;
using AgentTeam.Api;
using AgentTeam.Api.Endpoints;
using AgentTeam.Core.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy
            .AllowAnyOrigin()
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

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

var api = app.MapGroup("/api");
api.MapWorkspaceEndpoints();
api.MapAgentEndpoints();
api.MapTaskAndRunEndpoints();
api.MapScheduleEndpoints();
api.MapRuntimeEndpoints();

app.Run();

public partial class Program { }

