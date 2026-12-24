using Revision.Core.Maths;
namespace Revision.Core.Content;

/// <summary>What a student entered for one part. Stored as an immutable snapshot on submission.</summary>
public sealed class StudentResponse
{
    public List<string>? Choices { get; set; }
    /// <summary>Serialised <see cref="AnswerDocument"/>.</summary>
    public string? Document { get; set; }
    public string? Unit { get; set; }
    public List<List<string?>>? Grid { get; set; }
    /// <summary>Ink strokes in ISF, base64.</summary>
    public string? Ink { get; set; }
    public List<string>? Attachments { get; set; }

    public bool IsBlank
    {
        get
        {
            if (Choices is { Count: > 0 } || !string.IsNullOrEmpty(Ink) || Attachments is { Count: > 0 }) return false;
            if (Grid != null && Grid.Any(r => r.Any(c => !string.IsNullOrWhiteSpace(c)))) return false;
            return string.IsNullOrEmpty(Document) || MathSerializer.FromJson(Document).IsBlank;
        }
    }
    public string LinearText => string.IsNullOrEmpty(Document) ? "" : MathSerializer.ToLinear(MathSerializer.FromJson(Document));
    public string Latex => string.IsNullOrEmpty(Document) ? "" : MathSerializer.ToLatex(MathSerializer.FromJson(Document));
    public static StudentResponse FromText(string t, bool maths = false) => new() { Document = MathSerializer.ToJson(LinearParser.ParseDocument(t, maths)) };
}
