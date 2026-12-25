using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revision.Core.Content;
namespace Revision.App.ViewModels;

public sealed record OriginalFile(string Label, string Path);
public sealed record OriginalRow(string Series, List<OriginalFile> Files);
public sealed record OriginalGroup(string Name, List<OriginalRow> Rows);

/// <summary>Finds the original PDFs for a course in a folder arranged as Subject\Board\Paper.</summary>
public static partial class Originals
{
    static readonly string[] Months = ["January", "May", "June", "October", "November"];
    /// <summary>For example, OCR Maths B (MEI) is in Maths\OCR MEI, and Edexcel Biology A is in Biology\Edexcel A.</summary>
    public static string? Folder(string root, CourseInfo c)
    {
        var s = c.Subject; bool further = s.StartsWith("Further "), mei = s.Contains("(MEI)"); s = s.Replace("Further ", "").Replace(" (MEI)", ""); var letter = Letter().Match(s) is { Success: true } m ? m.Groups[1].Value : null; if (letter != null) s = s[..^2];
        string[] tries = further || mei ? [$"{c.Board}{(mei ? " MEI" : "")}{(further ? " Further" : "")}"] : letter != null ? [$"{c.Board} {letter}", c.Board] : [c.Board]; return tries.Select(t => Path.Combine(root, s, t)).FirstOrDefault(Directory.Exists);
    }
    public static (List<OriginalFile> specs, List<OriginalGroup> groups) Find(string folder)
    {
        var specs = Directory.GetFiles(folder, "Specification*.pdf").Order().Select(f => new OriginalFile(Path.GetFileNameWithoutExtension(f), f)).ToList(); var files = new List<(string group, string series, string kind, string path)>();
        foreach (var f in Directory.EnumerateFiles(folder, "*.pdf", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar); if (rel.Length < 3) continue; var kind = rel[^2] switch { "Question Papers" => "Question paper", "Mark Schemes" => "Mark scheme", _ => "Insert" }; var name = Path.GetFileNameWithoutExtension(f);
            var m = Name().Match(name); files.Add((string.Join(", ", rel[..^2]), m.Success ? (m.Groups[1].Value + " " + m.Groups[2].Value).Trim() : name, kind, f));
        }
        var groups = files.GroupBy(x => x.group).OrderBy(g => g.Key.StartsWith("AS ") ? 2 : g.Key.Contains("Mock") ? 1 : 0).ThenBy(g => g.Key).Select(g => new OriginalGroup(g.Key, g.GroupBy(x => x.series).OrderByDescending(r => When(r.Key)).ThenBy(r => r.Key).Select(r => new OriginalRow(r.Key, r.OrderBy(x => x.kind == "Question paper" ? 0 : x.kind == "Mark scheme" ? 1 : 2).Select(x => new OriginalFile(x.kind, x.path)).ToList())).ToList())).ToList();
        return (specs, groups);
    }
    static int When(string s) => Year().Match(s) is { Success: true } m ? int.Parse(m.Value) * 20 + Array.FindIndex(Months, s.Contains) : 0;
    [GeneratedRegex(@" ([AB])$")] private static partial Regex Letter();
    [GeneratedRegex(@"^(.*?)\s+(?:QP|MS|ER|ERR|IN|INS|Insert|SM|RB|DS|FS|Source)\b\s*(\([^)]*\))?", RegexOptions.IgnoreCase)] private static partial Regex Name();
    [GeneratedRegex(@"20\d\d")] private static partial Regex Year();
}

public sealed partial class OriginalsVM(ShellVM s) : PageVM(s)
{
    [ObservableProperty] public partial List<OriginalGroup> Groups { get; set; } = []; [ObservableProperty] public partial List<OriginalFile> Specs { get; set; } = []; [ObservableProperty] public partial string Summary { get; set; } = ""; [ObservableProperty] public partial bool Missing { get; set; }
    public override void Load()
    {
        Title = "Original papers"; var c = Shell.Course!.Info; Groups = []; Specs = []; Missing = S.PapersFolder == null; if (S.PapersFolder is not { } root) { Summary = "The original PDFs aren't on this PC. If you have them, choose the folder that contains a folder for each subject."; return; }
        if (Originals.Folder(root, c) is not { } dir) { Summary = $"There are no original papers for {c.Board} {c.Subject} in {root}."; return; } (Specs, Groups) = Originals.Find(dir); int n = Groups.Sum(g => g.Rows.Sum(r => r.Files.Count));
        Summary = $"{n} PDFs for {c.Board} {c.Subject}. They open in your PDF reader. To answer questions in the app, use Past papers or Topics.{(Specs.Count == 0 ? $" The {c.Board} specification isn't here, because {c.Board} doesn't allow automatic downloads." : "")}";
    }
    [RelayCommand] void OpenFile(OriginalFile f) { if (!f.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || !File.Exists(f.Path)) { Message = "That file has moved or been deleted."; return; } try { Process.Start(new ProcessStartInfo(f.Path) { UseShellExecute = true }); Message = null; } catch (System.ComponentModel.Win32Exception) { Message = "Windows couldn't open that PDF."; } }
    [RelayCommand] void ChooseFolder() { var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the folder that contains your subjects" }; if (d.ShowDialog() != true) return; St.SetSetting("app", "papers-folder", d.FolderName); Load(); }
}
