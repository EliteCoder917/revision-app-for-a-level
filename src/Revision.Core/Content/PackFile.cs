using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Revision.Core.Maths;
namespace Revision.Core.Content;

public sealed class PackException(string m) : Exception(m);

/// <summary>Reads and writes .revpack files: a zip with pack.json, assets and a SHA-256 manifest.</summary>
public static class PackFile
{
    public static void Write(Pack p, string path)
    {
        var problems = Validate(p); if (problems.Count > 0) throw new PackException(string.Join("\n", problems.Take(20)));
        var tmp = path + ".part"; if (File.Exists(tmp)) File.Delete(tmp);
        using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var m = new SortedDictionary<string, string>(StringComparer.Ordinal);
            void Put(string n, byte[] b) { m[n] = Hash(b); using var s = z.CreateEntry(n, CompressionLevel.Optimal).Open(); s.Write(b); }
            Put("pack.json", Encoding.UTF8.GetBytes(Json.To(p))); foreach (var (n, b) in p.Assets) Put("assets/" + n, b);
            using var ms = z.CreateEntry("manifest.json").Open(); ms.Write(Encoding.UTF8.GetBytes(Json.To(m)));
        }
        File.Move(tmp, path, true);
    }
    public static string Hash(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    public static Pack Read(string path)
    {
        try
        {
            using var z = ZipFile.OpenRead(path);
            byte[] Get(string n)
            {
                var e = z.GetEntry(n) ?? throw new PackException($"The pack is missing {n}."); if (e.Length > 200_000_000) throw new PackException($"{n} is too large.");
                using var s = e.Open(); using var o = new MemoryStream(); s.CopyTo(o); return o.ToArray();
            }
            var manifest = Json.From<Dictionary<string, string>>(Encoding.UTF8.GetString(Get("manifest.json")));
            foreach (var e in z.Entries) if (e.FullName != "manifest.json" && !manifest.ContainsKey(e.FullName)) throw new PackException($"The pack contains an unlisted file: {e.FullName}.");
            var files = manifest.ToDictionary(k => k.Key, k => { var b = Get(k.Key); return Hash(b) == k.Value ? b : throw new PackException($"{k.Key} is damaged. Download the pack again."); });
            if (!files.TryGetValue("pack.json", out var pj)) throw new PackException("The pack has no content list.");
            var p = Json.From<Pack>(Encoding.UTF8.GetString(pj));
            if (p.Schema > Pack.CurrentSchema) throw new PackException("This pack needs a newer version of the app.");
            p.Assets = files.Where(f => f.Key.StartsWith("assets/")).ToDictionary(f => f.Key[7..], f => f.Value);
            var problems = Validate(p); return problems.Count > 0 ? throw new PackException("The pack has errors:\n" + string.Join("\n", problems.Take(10))) : p;
        }
        catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { throw new PackException("This isn't a valid resource pack."); }
    }

    public static List<string> Validate(Pack p)
    {
        var e = new List<string>();
        if (p.Id == "") e.Add("The pack has no ID."); if (p.Course.Id == "") e.Add("The pack has no course.");
        var ids = new HashSet<string>(); var topics = p.Topics.Select(t => t.Id).ToHashSet(); var partIds = new HashSet<string>();
        foreach (var t in p.Topics) if (t.Parent != null && !topics.Contains(t.Parent)) e.Add($"Topic {t.Id} has an unknown parent.");
        foreach (var q in p.Questions)
        {
            if (!ids.Add(q.Id)) e.Add($"Question ID {q.Id} is used twice.");
            foreach (var t in q.Topics) if (!topics.Contains(t)) e.Add($"{q.Id}: unknown topic {t}.");
            if (!q.Leaves().Any()) e.Add($"{q.Id}: nothing to answer.");
            foreach (var l in q.Leaves())
            {
                if (!partIds.Add(l.Id)) e.Add($"Part ID {l.Id} is used twice.");
                if (l.Marks <= 0) e.Add($"{l.Id}: no marks.");
                var r = l.Response!; var s = l.Scheme; if (s == null) { e.Add($"{l.Id}: no mark scheme."); continue; }
                if (r.Type is ResponseType.Single or ResponseType.Multi)
                {
                    if (r.Options is not { Count: > 1 }) e.Add($"{l.Id}: needs at least two options.");
                    else if (s.Choices is not { Count: > 0 } || s.Choices.Any(c => r.Options.All(o => o.Id != c))) e.Add($"{l.Id}: the answer isn't one of the options.");
                    if (r.Type == ResponseType.Single && s.Choices?.Count != 1) e.Add($"{l.Id}: single choice needs exactly one answer.");
                    if (r.Type == ResponseType.Multi && r.Choose != s.Choices?.Count) e.Add($"{l.Id}: the number to choose doesn't match the answers.");
                }
                if (s.Criteria.Count > 0 && s.Levels == null)
                {
                    int total = s.Criteria.Where(c => c.Route == null).Sum(c => c.Marks) + s.Criteria.Where(c => c.Route != null).GroupBy(c => c.Route).Select(g => g.Sum(c => c.Marks)).DefaultIfEmpty(0).Max();
                    if (total < l.Marks) e.Add($"{l.Id}: the scheme only covers {total} of {l.Marks} marks.");
                    if (s.Criteria.Select(c => c.Id).Distinct().Count() != s.Criteria.Count) e.Add($"{l.Id}: repeated criterion ID.");
                }
            }
            foreach (var b in AllBlocks(q))
            {
                if (b.Asset != null && !p.Assets.ContainsKey(b.Asset)) e.Add($"{q.Id}: missing image {b.Asset}.");
                if (b.Type == BlockType.Maths) try { LinearParser.Parse(b.Text ?? ""); } catch (Exception x) { e.Add($"{q.Id}: bad equation ({x.Message})."); }
            }
        }
        foreach (var x in p.Papers)
        {
            foreach (var q in x.Questions) if (!ids.Contains(q)) e.Add($"Paper {x.Id}: unknown question {q}.");
            var qs = p.Questions.Where(q => x.Questions.Contains(q.Id)).ToList(); int total = qs.Where(q => q.OptionalGroup == null).Sum(q => q.Marks);
            foreach (var g in qs.Where(q => q.OptionalGroup != null).GroupBy(q => q.OptionalGroup!)) total += g.OrderByDescending(q => q.Marks).Take(x.OptionalGroups?.GetValueOrDefault(g.Key, 1) ?? 1).Sum(q => q.Marks);
            if (qs.Count > 0 && total != x.MaxMark) e.Add($"Paper {x.Id}: questions add up to {total}, not {x.MaxMark}.");
        }
        foreach (var b in p.Boundaries) e.AddRange(b.Validate().Select(m => $"Boundary {b.Id}: {m}"));
        return e;
    }
    public static IEnumerable<Block> AllBlocks(Question q)
    {
        static IEnumerable<Block> P(Part p) => p.Blocks.Concat(p.Response?.Options?.SelectMany(o => o.Blocks) ?? []).Concat(p.Parts?.SelectMany(P) ?? []).Concat(p.Scheme?.Solution ?? []).Concat(p.Scheme?.Printed ?? []);
        return q.Stimulus.Concat(q.Parts.SelectMany(P));
    }
}

public enum RunStyle { Normal, Bold, Italic, Maths }
public static class InlineText
{
    /// <summary>Splits text into plain, bold, italic and $maths$ runs. A backslash escapes a marker.</summary>
    public static List<(RunStyle style, string text)> Parse(string s)
    {
        var r = new List<(RunStyle, string)>(); var sb = new StringBuilder();
        void Flush() { if (sb.Length > 0) { r.Add((RunStyle.Normal, sb.ToString())); sb.Clear(); } }
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] is '$' or '*' && s[i] == '\\') { sb.Append(s[++i]); continue; }
            var (m, st) = s[i] == '$' ? ("$", RunStyle.Maths) : s[i] == '*' && i + 1 < s.Length && s[i + 1] == '*' ? ("**", RunStyle.Bold) : s[i] == '*' ? ("*", RunStyle.Italic) : ("", RunStyle.Normal);
            int e = m == "" ? -1 : s.IndexOf(m, i + m.Length, StringComparison.Ordinal);
            if (e > i + m.Length) { Flush(); r.Add((st, s[(i + m.Length)..e])); i = e + m.Length - 1; } else sb.Append(s[i]);
        }
        Flush(); return r;
    }
    public static string Plain(string s) => string.Concat(Parse(s).Select(r => r.text));
}
