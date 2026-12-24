using Revision.Core.Content;
using Revision.Core.Scoring;
namespace Revision.Data;

public sealed record Profile(string Id, string Name, string Colour, DateTime Created, string? CloudUser, string? Email);
public sealed class StudentCourse { public string Id { get; set; } = Guid.NewGuid().ToString("n"); public string ProfileId { get; set; } = ""; public CourseInfo Info { get; set; } = new(); public string? Target { get; set; } public DateTime? ExamDate { get; set; } public bool Archived { get; set; } public DateTime Updated { get; set; } public string Key => Info.Id; }
public enum SessionMode { Guided, UntimedMock, TimedMock, Topic, Retry }
public enum SessionState { Active, Finished }

public sealed class Session
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string ProfileId { get; set; } = "";
    public string CourseKey { get; set; } = "";
    public string? PaperId { get; set; }
    public string Title { get; set; } = "";
    public SessionMode Mode { get; set; }
    public List<string> QuestionIds { get; set; } = [];
    public Dictionary<string, int>? OptionalGroups { get; set; }
    public int Index { get; set; }
    public DateTime Started { get; set; } = DateTime.UtcNow;
    public DateTime? Finished { get; set; }
    public DateTime? Deadline { get; set; }
    public SessionState State { get; set; }
    public double ActiveSeconds { get; set; }
    /// <summary>The boundary used for the final grade, kept with the result.</summary>
    public string? BoundaryId { get; set; }
    public int? BoundaryVersion { get; set; }
    public string? RetryOf { get; set; }
    public bool IsMock => Mode is SessionMode.TimedMock or SessionMode.UntimedMock;
    /// <summary>Mock scores, hints and solutions stay hidden until the paper is finished.</summary>
    public bool FeedbackVisible => !IsMock || State == SessionState.Finished;
}

public sealed class ItemState { public string QuestionId { get; set; } = ""; public bool Flagged { get; set; } public bool Skipped { get; set; } public double Seconds { get; set; } public int Hints { get; set; } }
/// <summary>Facts needed for analytics, stored with the submission so history survives content changes.</summary>
public sealed class SubmissionMeta { public string Key { get; set; } = ""; public string? PaperId { get; set; } public List<string> Topics { get; set; } = []; public Provenance Source { get; set; } public int Difficulty { get; set; } public bool Timed { get; set; } public Dictionary<string, PartMeta> Parts { get; set; } = []; public string CourseKey { get; set; } = ""; public string Number { get; set; } = ""; }
public sealed class PartMeta { public int Max { get; set; } public ResponseType Type { get; set; } public string Label { get; set; } = ""; }
public sealed record Submission(string Id, string SessionId, string ProfileId, string QuestionId, int QuestionVersion, SubmissionMeta Meta, Dictionary<string, StudentResponse> Answers, double Seconds, bool Assisted, DateTime Submitted);
public sealed record StoredResult(string Id, string SubmissionId, string SessionId, string QuestionId, string PartId, PartMark Mark, bool Active, string? Supersedes, string? Reason, DateTime Created);
public sealed record Job(string Id, string SubmissionId, List<string> Parts, string State, int Tries, DateTime? NextTry, string? Error);
public sealed record InstalledPack(string Id, string Version, string Title, CourseInfo Course, string Licence, bool LocalOnly, DateTime Installed);
public sealed record QuestionRow(Question Q, string PackId, string CourseKey, DateTime Added);
public sealed record ImportSummary(string Title, int Added, int Updated, int Unchanged, int Retired, int Papers, int Boundaries);
public sealed record SyncItem(long Seq, string Kind, string Entity, string? Json, DateTime Updated, bool Deleted);
