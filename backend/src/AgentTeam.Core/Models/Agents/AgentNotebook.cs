namespace AgentTeam.Core.Models;

public sealed record MemorySource(TaskRecord Task, RunRecord Run);
public sealed record MemoryRevision(string Text, string Kind, string Project, string UpdatedAt);
public sealed record AgentMemory(string Id, string Kind, string Project, string Text, bool Pinned,
    string UpdatedAt, string[] SourceRunIds, MemoryRevision[] Revisions, string? LessonId = null,
    string? ReviewAfter = null, bool NeedsReview = false);
public sealed record Lesson(string Id, string Origin, string Text, string Project, string[] SourceRunIds,
    string UpdatedAt, bool Automatic = false);
public sealed record MemoryUse(string Id, string Kind, string[] SourceRunIds);
public sealed record ConversationTurn(string Id, string Question, string CreatedAt, string[] EvidenceIds,
    string? Answer = null, bool? Accurate = null);
public sealed record AgentConversation(string Id, List<ConversationTurn> Turns);

// Only owner-authored entries, corrections and exclusions are stored. Unedited experiences
// are projections of retained runs, including runs that predate the memory feature.
public sealed record AgentNotebook
{
    public string Revision { get; init; } = "";
    public List<AgentMemory> Entries { get; init; } = [];
    public HashSet<string> Forgotten { get; init; } = [];
    public List<AgentConversation> Threads { get; init; } = [];
}

public sealed record NotebookView(string Revision, AgentMemory[] Entries, List<AgentConversation> Threads, Lesson[] Lessons);
public sealed record NotebookRequest(string Action, string Revision, string? Id = null, string? Text = null,
    string? Kind = null, string? Project = null, bool Pinned = false, string[]? SourceRunIds = null,
    string? LessonId = null, bool? Accurate = null);
