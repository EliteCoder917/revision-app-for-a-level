using Revision.Core.Content;
using Revision.Core.Scoring;
using Revision.Data;
using Revision.Services;
namespace Revision.Tests;

/// <summary>Checks private packs when they exist on this PC. Skips quietly elsewhere, because they are never committed.</summary>
public class LocalPackTests
{
    static string? Folder() { var d = AppContext.BaseDirectory; while (d != null && !File.Exists(Path.Combine(d, "Revision.slnx"))) d = Path.GetDirectoryName(d); var p = d == null ? "" : Path.Combine(d, "local-packs"); return Directory.Exists(p) ? p : null; }
    [Fact]
    public async Task Private_packs_install_and_a_real_paper_is_graded_with_its_own_boundaries()
    {
        if (Folder() is not { } dir) return; using var s = Fx.NewStore(); int graded = 0; var pr = s.CreateProfile("A"); await using var m = new MarkingService(s, () => null);
        foreach (var f in Directory.GetFiles(dir, "*.revpack")) s.Import(PackFile.Read(f), PackFile.Hash(File.ReadAllBytes(f)));
        foreach (var c in s.AvailableCourses()) foreach (var p in s.Papers(c.Id).Where(p => !p.Code.EndsWith("-part")).Take(40))
        {
            var x = new Session { ProfileId = pr.Id, CourseKey = c.Id, PaperId = p.Id, QuestionIds = p.Questions, Mode = SessionMode.UntimedMock }; s.SaveSession(x); m.Finish(x, true); var (t, g) = m.Outcome(x); Assert.True(t.Final); Assert.Equal((0, p.MaxMark), (t.Mark, t.Max));
            if (g?.Grade != null) { Assert.Equal("U", g.Grade); Assert.Equal("Estimated paper grade", g.Label); graded++; var b = s.Boundary(g.BoundaryId!, g.BoundaryVersion!.Value)!; Assert.Equal((p.Year, p.Code, (double)p.MaxMark), (b.Year, b.Component, b.MaxMark)); foreach (var th in b.Thresholds) { Assert.Equal(th.Grade, GradeEngine.Grade(th.Min, t.Max, b).Grade); Assert.NotEqual(th.Grade, GradeEngine.Grade(th.Min - 1, t.Max, b).Grade); } }
        }
        if (s.Packs().Count > 0) Assert.True(graded > 0);
        if (Path.Combine(dir, "grade-boundaries.json") is var j && File.Exists(j)) { var l = Json.From<List<BoundarySet>>(File.ReadAllText(j)); Assert.All(l, b => Assert.Empty(b.Validate())); Assert.True(l.Count > 1000); }
    }
}
