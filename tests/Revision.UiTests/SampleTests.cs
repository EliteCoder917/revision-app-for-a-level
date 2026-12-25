using Revision.App.ViewModels;
namespace Revision.UiTests;

public class SampleTests
{
    [Fact]
    public void Made_up_packs_are_taken_out_of_an_existing_copy() => Host.Run(() =>
    {
        var (s, w, vm) = Host.Open(Host.TempDir()); Assert.Equal(3, s.Store.Packs().Count); s.RemoveSamples(); Assert.Equal(3, s.Store.Packs().Count); // still bundled here, because these are the test files
        var folder = System.IO.Path.Combine(AppContext.BaseDirectory, "packs"); var aside = folder + "-aside"; System.IO.Directory.Move(folder, aside);
        try { s.RemoveSamples(); Assert.Empty(s.Store.Packs()); Assert.Empty(s.Store.Questions("edexcel-9ma0")); Assert.Empty(s.Store.Papers("edexcel-9ma0")); Assert.Empty(s.Store.Boundaries()); } finally { System.IO.Directory.Move(aside, folder); }
    });
}
