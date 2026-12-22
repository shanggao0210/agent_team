using AgentTeam.Core.Contracts;
using AgentTeam.Core.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentTeam.Core.Services;

/// <summary>
/// Durable scheduler background worker: polls enabled schedules and triggers tasks when due.
/// Survives backend restarts because schedule state is persisted in IDataStore (SQLite or Azure PostgreSQL).
/// </summary>
public sealed class SchedulerBackgroundService : BackgroundService
{
    private readonly IDataStore _dataStore;
    private readonly TaskOrchestratorService _orchestrator;
    private readonly RunnerOptions _options;
    private readonly ILogger<SchedulerBackgroundService> _logger;

    public SchedulerBackgroundService(
        IDataStore dataStore,
        TaskOrchestratorService orchestrator,
        IOptions<RunnerOptions> options,
        ILogger<SchedulerBackgroundService> logger)
    {
        _dataStore = dataStore;
        _orchestrator = orchestrator;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.SchedulerPollSeconds));
        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _orchestrator.ReconcileDevicesAsync(stoppingToken);
                await CheckDueSchedulesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while evaluating scheduled tasks");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task CheckDueSchedulesAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var schedules = await _dataStore.GetSchedulesAsync(ct);

        foreach (var sched in schedules)
        {
            if (!sched.Enabled) continue;
            if (!DateTimeOffset.TryParse(sched.NextOccurrenceAt, out var dueAt)) continue;
            if (dueAt > now) continue;

            _logger.LogInformation("Triggering due schedule {ScheduleId} ({ScheduleName})", sched.Id, sched.Name);
            var res = await _orchestrator.TriggerScheduleNowAsync(sched.Id, ct, sched);
            if (!res.Ok)
            {
                _logger.LogWarning("Due schedule {ScheduleId} could not start: {Error}", sched.Id, res.Error);
            }
        }
    }
}
