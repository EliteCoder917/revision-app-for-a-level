using System.Text.Json;
using System.Text.Json.Serialization;
namespace Revision.Core.Content;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    public static string To<T>(T v) => JsonSerializer.Serialize(v, Options);
    public static T From<T>(string s) => JsonSerializer.Deserialize<T>(s, Options) ?? throw new InvalidDataException("Empty JSON.");
}

/// <summary>Where the content came from. Generated and example material is always labelled in the UI.</summary>
public enum Provenance { Original, PastPaper, Generated, Example }
public enum BlockType { Text, Heading, Maths, Table, Figure, Instruction, Code }

/// <summary>One piece of a question. Text supports $inline maths$, *italic* and **bold**.</summary>
public sealed class Block
{
    public BlockType Type { get; set; }
    public string? Text { get; set; }
    public List<List<string>>? Rows { get; set; }
    public bool HeaderRow { get; set; }
    public string? Asset { get; set; }
    public string? Caption { get; set; }
    /// <summary>Description for screen readers.</summary>
    public string? Alt { get; set; }
    public static Block T(string s) => new() { Type = BlockType.Text, Text = s };
}

public enum ResponseType { None, Single, Multi, Numeric, Short, Working, Extended, Maths, Drawing, Table }
public sealed class Option { public string Id { get; set; } = ""; public List<Block> Blocks { get; set; } = []; }

public sealed class ResponseSpec
{
    public ResponseType Type { get; set; }
    public List<Option>? Options { get; set; }
    /// <summary>Exact number of options to choose in a multi-select question.</summary>
    public int Choose { get; set; }
    public string? Unit { get; set; }
    public List<string>? UnitChoices { get; set; }
    public string? Label { get; set; }
    public int Lines { get; set; }
    /// <summary>Editable table: null cells are answer cells.</summary>
    public List<List<string?>>? Grid { get; set; }
    public string? Background { get; set; }
}

public sealed class Criterion
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public int Marks { get; set; } = 1;
    /// <summary>M method, A accuracy, B independent, C communication, L level.</summary>
    public string Kind { get; set; } = "B";
    public List<string>? DependsOn { get; set; }
    /// <summary>Criteria sharing a group are alternative routes; only the best route counts.</summary>
    public string? Route { get; set; }
    /// <summary>Text or values that satisfy this criterion under local rules.</summary>
    public List<string>? Accept { get; set; }
}
public sealed class LevelDescriptor { public int Level { get; set; } public int Min { get; set; } public int Max { get; set; } public string Text { get; set; } = ""; }

public sealed class Scheme
{
    public List<string>? Choices { get; set; }
    public double? Value { get; set; }
    public double? Tolerance { get; set; }
    public double? RelTolerance { get; set; }
    public int? SigFigs { get; set; }
    public string? Unit { get; set; }
    /// <summary>Other accepted units and the factor converting them to <see cref="Unit"/>.</summary>
    public Dictionary<string, double>? UnitFactors { get; set; }
    public string? Expression { get; set; }
    public List<string>? AcceptText { get; set; }
    public List<List<string?>>? Grid { get; set; }
    public List<Criterion> Criteria { get; set; } = [];
    public List<LevelDescriptor>? Levels { get; set; }
    public string? Notes { get; set; }
    /// <summary>Pictures of the official scheme, used when its text couldn't be read reliably.</summary>
    public List<Block>? Printed { get; set; }
    public List<Block>? Solution { get; set; }
}

public sealed class Part
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public List<Block> Blocks { get; set; } = [];
    public int Marks { get; set; }
    public ResponseSpec? Response { get; set; }
    public Scheme? Scheme { get; set; }
    public List<Part>? Parts { get; set; }
    public List<string>? DependsOn { get; set; }
    public List<string>? Hints { get; set; }
    [JsonIgnore] public bool Scorable => Response is { Type: not ResponseType.None };
    public IEnumerable<Part> Leaves() => Parts is { Count: > 0 } ? Parts.SelectMany(p => p.Leaves()) : [this];
}

public sealed class Question
{
    /// <summary>The wording is a picture from the paper, because it couldn't be rebuilt reliably.</summary>
    public bool AsPrinted { get; set; }
    public string Id { get; set; } = "";
    /// <summary>Stable identity shared by the same question in different packs.</summary>
    public string? CanonicalId { get; set; }
    public int Version { get; set; } = 1;
    public string Number { get; set; } = "";
    public string? Section { get; set; }
    public string? Title { get; set; }
    public List<Block> Stimulus { get; set; } = [];
    public List<Part> Parts { get; set; } = [];
    public List<string> Topics { get; set; } = [];
    public int Difficulty { get; set; } = 2;
    public Provenance Provenance { get; set; }
    public string? Source { get; set; }
    /// <summary>True only after a person has compared the question with its source.</summary>
    public bool Reviewed { get; set; }
    public string? OptionalGroup { get; set; }
    public bool? Calculator { get; set; }
    [JsonIgnore] public string Key => CanonicalId ?? Id;
    [JsonIgnore] public int Marks => Leaves().Sum(p => p.Marks);
    public IEnumerable<Part> Leaves() => Parts.SelectMany(p => p.Leaves()).Where(p => p.Scorable);
}

public sealed class Topic { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string? Parent { get; set; } public string Level { get; set; } = "topic"; public string? Module { get; set; } }

public sealed class Paper
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public string? Series { get; set; }
    public int Year { get; set; }
    public string? Variant { get; set; }
    public int MaxMark { get; set; }
    public int Minutes { get; set; }
    public bool CalculatorAllowed { get; set; } = true;
    public string? Rules { get; set; }
    public List<string> Questions { get; set; } = [];
    /// <summary>For papers with a choice: group name to the number of questions that must be answered.</summary>
    public Dictionary<string, int>? OptionalGroups { get; set; }
    public Provenance Provenance { get; set; }
    public string? SourceUrl { get; set; }
}

public sealed class CourseInfo
{
    public string Id { get; set; } = "";
    public string Qualification { get; set; } = "A level";
    public string Board { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Specification { get; set; } = "";
    public List<string>? Modules { get; set; }
    public override string ToString() => $"{Board} {Qualification} {Subject}";
}

public sealed class Pack
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Title { get; set; } = "";
    public string Licence { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>Local-only packs are never uploaded or offered for sharing.</summary>
    public bool LocalOnly { get; set; }
    public CourseInfo Course { get; set; } = new();
    public List<Topic> Topics { get; set; } = [];
    public List<Paper> Papers { get; set; } = [];
    public List<Question> Questions { get; set; } = [];
    public List<Scoring.BoundarySet> Boundaries { get; set; } = [];
    [JsonIgnore] public Dictionary<string, byte[]> Assets { get; set; } = [];
}
