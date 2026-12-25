using System.IO;
using System.Windows;
using System.Windows.Controls;
using Revision.App.Controls;
using Revision.App.ViewModels;
using Revision.Core.Content;
namespace Revision.UiTests;

/// <summary>Opt-in: draws questions from a private pack so a person can compare them with the source. Set REVISE_SHOT_PACK and REVISE_SHOT_IDS.</summary>
public class PackShots
{
    [Fact] public void Render_requested_questions() => Host.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("REVISE_SHOT_PACK") is not { Length: > 0 } f) return; var ids = Environment.GetEnvironmentVariable("REVISE_SHOT_IDS")!.Split(','); var pack = PackFile.Read(f); var (s, w, vm) = Host.Open(Host.TempDir()); s.Install(f); vm.SignIn(s.Store.CreateProfile("Check")); Host.Pump(); s.Store.SaveCourse(new Revision.Data.StudentCourse { ProfileId = s.Profile!.Id, Info = pack.Course }); vm.RefreshCourses(); vm.Course = vm.Courses.First();
        foreach (var id in ids) { SessionVM.Start(vm, [id], id); var se = (SessionVM)vm.Page!; Host.Pump(); var q = se.Current!; q.SplitStimulus = false; var v = new QuestionView { DataContext = q, Width = 720, Margin = new Thickness(16) }; var host = new Window { Content = new ScrollViewer { Content = v, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden }, Width = 780, Height = 4000, Left = -6000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false }; host.Show(); Host.Pump(60); Host.Shot(v, "pack-" + id, 1); host.Close(); vm.Back(); Host.Pump(); }
        Host.Close(s, w);
    });

    /// <summary>Starts the app with private packs, as an owner's own installer does. Only runs when REVISE_PRIVATE_PACKS names their folder.</summary>
    [Fact]
    public void Private_packs_load_by_themselves_and_originals_open() => Host.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("REVISE_PRIVATE_PACKS") is not { Length: > 0 } packs) return; var root = Environment.GetEnvironmentVariable("REVISE_PRIVATE_PAPERS"); var cfg = new Services.AppConfig { PapersFolder = root };
        var (s, w, vm) = Host.Open(Host.TempDir(), c: cfg); cfg.LibraryFolders.Add(packs); var clock = System.Diagnostics.Stopwatch.StartNew(); s.Start(); var started = clock.ElapsedMilliseconds; vm.Open("Resources"); w.Hide(); w.Show(); s.Profile = s.Store.CreateProfile("Sam"); vm.SignIn(s.Profile);
        foreach (var (b, spec) in new[] { ("ocr", "h446"), ("edexcel", "9ma0"), ("edexcel", "9ph0") }) s.Store.SaveCourse(new Revision.Data.StudentCourse { ProfileId = s.Profile.Id, Info = App.ViewModels.Catalogue.All.First(c => c.Id == $"{b}-{spec}"), Target = "A", ExamDate = new DateTime(2027, 6, 1) }); vm.RefreshCourses(); vm.Open("Subjects"); Host.Pump(40); Host.Shot(w, "60-subjects-loading");
        var ready = clock.ElapsedMilliseconds; long worst = 0; while (s.Installing && clock.Elapsed.TotalSeconds < 100) { var t = System.Diagnostics.Stopwatch.StartNew(); Host.Pump(20); worst = Math.Max(worst, t.ElapsedMilliseconds); } Host.Pump(100); var secs = clock.Elapsed.TotalSeconds; vm.Open("Subjects"); Host.Shot(w, "61-subjects"); vm.Open("Resources"); Host.Shot(w, "62-resources");
        vm.Course = vm.Courses.First(c => c.Info.Specification == "H446"); vm.Open("Past papers"); Host.Shot(w, "63-cs-papers"); vm.Open("Original papers"); Host.Shot(w, "64-originals"); var o = (App.ViewModels.OriginalsVM)vm.Page!; var qs = s.Store.Questions("ocr-h446");
        vm.Course = vm.Courses.First(c => c.Info.Specification == "9MA0"); vm.Open("Past papers"); Host.Shot(w, "65-maths-papers"); var pq = s.Store.Questions("edexcel-9ma0").Select(r => r.Q).First(q => q.Id == "edexcel-9ma0-01-june-2024-q3"); App.ViewModels.SessionVM.Start(vm, [pq.Id], "Printed question"); Host.Pump(60); Host.Shot(w, "66-printed"); var se = (App.ViewModels.SessionVM)vm.Page!; foreach (var e in Host.All<App.Controls.MathEditor>(w).Where(x => x.IsVisible).ToList()) { e.Focus(); Host.Type(e, "x=3"); } Host.Pump(); se.SubmitCommand.Execute(null); Host.Pump(200); foreach (var sv in Host.All<System.Windows.Controls.ScrollViewer>(w).Where(v => v.ScrollableHeight > 100)) sv.ScrollToVerticalOffset(560); Host.Pump(60); Host.Shot(w, "67-printed-marking");
        System.IO.File.WriteAllText(System.IO.Path.Combine(Host.Shots, "private.txt"), $"{secs:0.0}s to load, start {started}ms, first page {ready}ms, longest pause {worst}ms, {s.Store.Packs().Count} packs, {qs.Count} CS questions, {s.Store.Boundaries().Count} boundary sets, {o.Groups.Sum(g => g.Rows.Sum(r => r.Files.Count))} originals"); Assert.False(s.Installing); Assert.True(qs.Count > 100);
    });
}
