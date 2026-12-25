using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;

namespace AgentTeam.Core.Services;

public sealed partial class TaskOrchestratorService
{
    private static string LessonScope(TaskRecord task) => Digest(JsonSerializer.Serialize(new
    {
        task.RuntimeId, task.Workspace, task.RepositoryBinding, task.Repositories,
        Objective = Regex.Replace(task.Objective.Trim(), @"\s+", " ").ToUpperInvariant()
    }));

    private static bool Successful(MemorySource source) => source.Run.State == "completed" &&
        source.Run.ManagerRating is null or >= 4 && string.IsNullOrWhiteSpace(source.Run.ManagerFeedback) &&
        string.IsNullOrWhiteSpace(source.Run.AttentionNote);

    // Project lessons from retained structured evidence on demand, never in the delivery or approval path.
    private Lesson[] Lessons(AgentNotebook book, IEnumerable<MemorySource> history, IEnumerable<CoachingNote>? notes)
    {
        var now = _clock.GetUtcNow();
        var cutoff = now.AddDays(-90);
        var lessons = new Dictionary<string, Lesson>();
        void Add(Lesson lesson)
        {
            if (!book.Forgotten.Contains(lesson.Id)) lessons.TryAdd(lesson.Id, lesson);
        }
        foreach (var note in notes ?? [])
        {
            if (note.Category is not ("coaching" or "goal") || string.IsNullOrWhiteSpace(note.Text)) continue;
            Add(new($"coach:{Digest(note.Text.Trim())}", "coaching", Clip(note.Text.Trim(), 1599), "", [], note.CreatedAt));
        }

        foreach (var group in history.Where(s => !book.Forgotten.Contains($"run:{s.Run.Id}") &&
            DateTimeOffset.TryParse(s.Run.EndedAt, out var at) && at >= cutoff && at <= now)
            .GroupBy(s => LessonScope(s.Task)))
        {
            var recent = group.OrderByDescending(s => DateTimeOffset.Parse(s.Run.EndedAt!)).ToArray();
            var (task, latest) = recent[0];
            var project = Clip(string.Join(", ", task.Repositories ?? []), 79);
            foreach (var (_, run) in recent)
            {
                if (!string.IsNullOrWhiteSpace(run.ManagerFeedback))
                {
                    var feedback = run.ManagerFeedback.Trim();
                    Add(new($"feedback:{Digest(group.Key + feedback)}", "feedback", Clip(feedback, 1599), project,
                        [run.Id], run.EndedAt!));
                }
            }
            var objective = Clip(task.Objective, 300);
            if (latest.State == "failed")
            {
                Add(new($"failure:{group.Key}", "failure",
                    $"Before repeating \"{objective}\", review the previous failure and verify its cause is resolved.",
                    project, [latest.Id], latest.EndedAt!));
                continue;
            }
            if (recent.Length < 2 || !Successful(recent[0]) || latest.RetryOf != null) continue;
            var checks = latest.PassedChecks ?? [];
            var matching = recent.TakeWhile(s => Successful(s) && s.Run.RetryOf == null &&
                s.Run.AgentVersion == latest.AgentVersion && (s.Run.PassedChecks ?? []).SequenceEqual(checks))
                .DistinctBy(s => s.Task.Id).Take(5).ToArray();
            if (matching.Length < 2) continue;
            var procedure = checks.Length > 0
                ? $"Previously successful checks: {string.Join(", ", checks)}. Revalidate them if still applicable and granted."
                : "Compare the previous successful runs and verify the current requirements before reusing their approach.";
            Add(new($"pattern:{group.Key}", "repeated success",
                $"For \"{objective}\": {procedure}", project, matching.Select(s => s.Run.Id).ToArray(), latest.EndedAt!, true));
        }
        return lessons.Values.OrderByDescending(l => l.UpdatedAt).ToArray();
    }

    private AgentMemory Reviewed(AgentMemory memory, Dictionary<string, MemorySource> sources,
        Dictionary<string, string> conflicts)
    {
        if (memory.LessonId == null) return memory;
        var stale = !DateTimeOffset.TryParse(memory.ReviewAfter, out var expiry) || expiry <= _clock.GetUtcNow() ||
            memory.SourceRunIds.Any(id => conflicts.TryGetValue(LessonScope(sources[id].Task), out var conflict) &&
                string.CompareOrdinal(conflict, memory.UpdatedAt) > 0);
        return memory with { NeedsReview = stale };
    }

    private NotebookView ViewNotebook(AgentDefinition agent, AgentNotebook book, Dictionary<string, MemorySource> sources) =>
        new(book.Revision, Entries(book, sources), book.Threads, Lessons(book, sources.Values, agent.CoachingNotes));
}
