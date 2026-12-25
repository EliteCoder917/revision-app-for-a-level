using System.Net;
using System.Text;
using Revision.Core.Ai;
using Revision.Core.Content;
using Revision.Core.Scoring;
using Revision.Data;
using Revision.Services;
namespace Revision.Tests;

static class Fx
{
    public static string Dir() { var d = Path.Combine(Path.GetTempPath(), "revise-tests", Guid.NewGuid().ToString("n")); Directory.CreateDirectory(d); return d; }
    public static Store NewStore(string? dir = null) => new(new Database(Path.Combine(dir ?? Dir(), "t.db")));
    public static Question Written(string id, int marks, string topic = "t1") => new()
    {
        Id = id, Number = id, Topics = [topic], Reviewed = true,
        Parts = [new Part { Id = id + "-p", Marks = marks, Blocks = [Block.T("Explain " + id + " in your own words.")], Response = new ResponseSpec { Type = ResponseType.Extended }, Scheme = new Scheme { Criteria = Enumerable.Range(1, marks).Select(i => new Criterion { Id = "c" + i, Text = "point " + i }).ToList() } }]
    };
    public static Pack Pack(string id, IEnumerable<Question> qs, string course = "test-physics", string board = "Edexcel", Paper? paper = null, params BoundarySet[] b)
    {
        var l = qs.ToList(); var p = new Pack { Id = id, Title = id, Licence = "test", Course = new CourseInfo { Id = course, Board = board, Subject = "Physics", Specification = "9PH0" }, Topics = [new Topic { Id = "t1", Name = "Mechanics" }, new Topic { Id = "t2", Name = "Waves" }], Questions = l, Boundaries = [.. b] };
        if (paper != null) { paper.Questions = l.Select(q => q.Id).ToList(); paper.MaxMark = l.Sum(q => q.Marks); p.Papers.Add(paper); } return p;
    }
    public static BoundarySet Bounds(double max, params (string g, double m)[] t) => new() { Id = "b1", Board = "Edexcel", Subject = "Physics", Specification = "9PH0", Series = "June", Year = 2023, Component = "01", MaxMark = max, Type = BoundaryType.Example, Source = "fixture", Thresholds = t.Select(x => new Threshold { Grade = x.g, Min = x.m }).ToList() };
    public static Paper Paper(string id = "paper1") => new() { Id = id, Title = "Paper 1", Code = "01", Series = "June", Year = 2023, Minutes = 30 };
    public static Session Session(Store s, string profile, IEnumerable<string> q, SessionMode m = SessionMode.Guided, string? paper = null, string course = "test-physics") { var x = new Session { ProfileId = profile, CourseKey = course, PaperId = paper, Mode = m, QuestionIds = q.ToList(), Title = "t" }; s.SaveSession(x); return x; }
    public static Dictionary<string, StudentResponse> Ans(Question q, string text) => new() { [q.Leaves().First().Id] = StudentResponse.FromText(text) };
    public static PartMark Award(string part, int a, int max, string src = "fake") => new() { PartId = part, Awarded = a, Max = max, Source = MarkSource.Ai, Model = src, Causes = a < max ? [LossCause.Reasoning] : null };
}
/// <summary>Stand-in for a model. Replies are controlled by the test.</summary>
sealed class FakeAi(Func<MarkingRequest, CancellationToken, Task<MarkingReply>> f) : IAiProvider
{
    public int Calls; public string Name => "fake"; public bool Configured { get; set; } = true; public bool SupportsImages { get; init; }
    public Task<MarkingReply> MarkAsync(MarkingRequest r, CancellationToken ct) { Interlocked.Increment(ref Calls); return f(r, ct); }
    public Task<(Question, string)> GenerateAsync(GenerationRequest r, CancellationToken ct) => throw new NotSupportedException();
}
sealed class FakeHttp(Func<HttpRequestMessage, string, (HttpStatusCode, string)> f) : HttpMessageHandler
{
    public List<(string path, string body, string? auth)> Log = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { var b = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct); Log.Add((r.RequestUri!.PathAndQuery, b, r.Headers.Authorization?.Parameter)); var (c, t) = f(r, b); return new HttpResponseMessage(c) { Content = new StringContent(t, Encoding.UTF8, "application/json") }; }
}
