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
}
