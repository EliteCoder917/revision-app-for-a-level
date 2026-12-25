using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Revision.Core.Ai;
using Revision.Core.Content;
namespace Revision.Services;

static class Http
{
    /// <summary>Sends a request and turns transport failures into clear errors.</summary>
    public static async Task<JsonNode> Json(HttpClient h, HttpRequestMessage m, TimeSpan timeout, CancellationToken ct, Func<HttpStatusCode, JsonNode?, AiException?>? explain = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        try
        {
            using var r = await h.SendAsync(m, cts.Token); var body = await r.Content.ReadAsStringAsync(cts.Token); JsonNode? j = null; try { j = JsonNode.Parse(body); } catch (System.Text.Json.JsonException) { }
            if (r.IsSuccessStatusCode) return j ?? throw new AiException(AiFailure.BadResponse, "The service sent an unreadable reply.");
            if (explain?.Invoke(r.StatusCode, j) is { } known) throw known;
            var code = j is JsonObject && j["code"] is JsonValue cv && cv.TryGetValue<string>(out var cs) ? cs : null; var retry = r.Headers.RetryAfter?.Delta;
            throw (r.StatusCode, code) switch
            {
                (_, "gemini_disabled" or "provider_disabled") => new AiException(AiFailure.Disabled, "AI marking is switched off at the moment."),
                (_, "not_configured") => new AiException(AiFailure.NotConfigured, "AI marking hasn't been set up yet."),
                (_, "out_of_allowance") => new AiException(AiFailure.OutOfAllowance, "You've used your share of today's free AI marking. Your answer is queued until it resets."),
                (_, "free_limit") => new AiException(AiFailure.OutOfAllowance, "Today's free AI marking has been used up. Your answer is queued until it resets."),
                (HttpStatusCode.TooManyRequests, _) => new AiException(AiFailure.RateLimited, "The AI service is busy. Your answer is queued.", retry ?? TimeSpan.FromSeconds(30)),
                (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, _) => new AiException(AiFailure.Unauthorised, "Log in again to use AI marking."),
                ( >= HttpStatusCode.InternalServerError, _) => new AiException(AiFailure.ProviderError, "The AI service had a problem. Your answer is queued."),
                _ => new AiException(AiFailure.BadResponse, "The AI service rejected the request.")
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiException(AiFailure.Timeout, "The AI service took too long. Your answer is queued."); }
        catch (HttpRequestException) { throw new AiException(AiFailure.Offline, "Can't reach the AI service. Your answer is queued."); }
    }
}

/// <summary>LM Studio, Ollama or any other OpenAI-compatible server on this PC or a private address.</summary>
public sealed class OpenAiCompatibleProvider(HttpClient http, Uri? endpoint, string model, string? key = null, TimeSpan? timeout = null, bool images = false) : IAiProvider
{
    public string Name => $"Local model ({model})";
    public bool Configured => endpoint != null && model != "";
    public bool SupportsImages => images;
    async Task<(string text, int i, int o)> Chat(string system, string user, string? schema, IReadOnlyList<byte[]>? img, CancellationToken ct)
    {
        if (!Configured) throw new AiException(AiFailure.NotConfigured, "Add a local model in Settings first.");
        if (endpoint!.Scheme != "https" && !endpoint.IsLoopback) throw new AiException(AiFailure.NotConfigured, "Use https for a model that isn't on this PC.");
        JsonNode content = user; if (images && img is { Count: > 0 }) content = new JsonArray([new JsonObject { ["type"] = "text", ["text"] = user }, .. img.Select(b => (JsonNode)new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + Convert.ToBase64String(b) } })]);
        var body = new JsonObject { ["model"] = model, ["temperature"] = 0, ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = content }) };
        body["response_format"] = schema == null ? new JsonObject { ["type"] = "json_object" } : new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "marking", ["schema"] = JsonNode.Parse(schema) } };
        var m = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.ToString().TrimEnd('/') + "/chat/completions")) { Content = JsonContent.Create(body) }; if (!string.IsNullOrEmpty(key)) m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var j = await Http.Json(http, m, timeout ?? TimeSpan.FromMinutes(3), ct); var t = (string?)j["choices"]?[0]?["message"]?["content"] ?? throw new AiException(AiFailure.BadResponse, "The model sent an empty reply.");
        return (t, (int?)j["usage"]?["prompt_tokens"] ?? 0, (int?)j["usage"]?["completion_tokens"] ?? 0);
    }
    public async Task<MarkingReply> MarkAsync(MarkingRequest r, CancellationToken ct) { var (t, i, o) = await Chat(MarkingPrompt.System, MarkingPrompt.User(r), MarkingPrompt.Schema, r.Images, ct); return new(MarkingValidator.Validate(t, r.Parts, model), model, i, o); }
    public async Task<(Question, string)> GenerateAsync(GenerationRequest r, CancellationToken ct) { var (t, _, _) = await Chat(GenerationPrompt.System, GenerationPrompt.User(r), null, null, ct); return (GenerationPrompt.Parse(t, r, model), model); }
}

/// <summary>Google Gemini with the user's own key. The key comes from Windows Credential Manager and only ever goes to Google.</summary>
public sealed class GeminiProvider(HttpClient http, string? key, string model) : IAiProvider
{
    public const string DefaultModel = "gemini-3.5-flash-lite";
    public string Name => $"Google Gemini ({model})";
    public bool Configured => !string.IsNullOrWhiteSpace(key) && model != "";
    public bool SupportsImages => true; // pictures of printed questions only: the student's own photos and drawings are never uploaded
    async Task<(string text, int i, int o)> Ask(string system, string user, string? schema, IReadOnlyList<byte[]>? images, CancellationToken ct)
    {
        if (!Configured) throw new AiException(AiFailure.NotConfigured, "Add your Gemini key in Settings first.");
        var cfg = new JsonObject { ["temperature"] = 0, ["maxOutputTokens"] = 8192, ["responseMimeType"] = "application/json", ["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "low" } }; if (schema != null) cfg["responseJsonSchema"] = JsonNode.Parse(schema);
        var body = new JsonObject { ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) }, ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray([new JsonObject { ["text"] = user }, .. (images ?? []).Select(b => (JsonNode)new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = "image/png", ["data"] = Convert.ToBase64String(b) } })]) }), ["generationConfig"] = cfg };
        var m = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent") { Content = JsonContent.Create(body) }; m.Headers.Add("x-goog-api-key", key!.Trim());
        var j = await Http.Json(http, m, TimeSpan.FromMinutes(2), ct, (s, e) => s switch
        {
            HttpStatusCode.BadRequest when e?.ToJsonString().Contains("API_KEY_INVALID") == true => new AiException(AiFailure.Unauthorised, "Google didn't accept that key. Check it in Settings."),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiException(AiFailure.Unauthorised, "Google didn't accept that key. Check it in Settings."),
            HttpStatusCode.NotFound => new AiException(AiFailure.NotConfigured, $"Google doesn't have a model called {model}."),
            HttpStatusCode.TooManyRequests => new AiException(AiFailure.RateLimited, "You've reached Google's limit for now. Your answer is queued.", TimeSpan.FromMinutes(1)),
            _ => null
        });
        var c = j["candidates"]?[0]; var t = string.Concat((c?["content"]?["parts"]?.AsArray() ?? []).Where(p => (bool?)p?["thought"] != true).Select(p => (string?)p?["text"]));
        if (t == "" || (string?)c?["finishReason"] is { } f and not "STOP") throw new AiException(AiFailure.BadResponse, "Gemini didn't return a complete reply.");
        var u = j["usageMetadata"]; return (t, (int?)u?["promptTokenCount"] ?? 0, ((int?)u?["candidatesTokenCount"] ?? 0) + ((int?)u?["thoughtsTokenCount"] ?? 0));
    }
    public async Task<MarkingReply> MarkAsync(MarkingRequest r, CancellationToken ct) { var (t, i, o) = await Ask(MarkingPrompt.System, MarkingPrompt.User(r), MarkingPrompt.Schema, r.Images, ct); return new(MarkingValidator.Validate(t, r.Parts, model), model, i, o); }
    public async Task<(Question, string)> GenerateAsync(GenerationRequest r, CancellationToken ct) { var (t, _, _) = await Ask(GenerationPrompt.System, GenerationPrompt.User(r), null, null, ct); return (GenerationPrompt.Parse(t, r, model), model); }
}

/// <summary>The shared service. Provider keys, limits and usage all live on the server.</summary>
public sealed class GatewayProvider(HttpClient http, AppConfig cfg, Func<CancellationToken, Task<string?>> token) : IAiProvider
{
    public string Name => "AI marking with your account";
    public bool Configured => cfg.CloudConfigured;
    public bool SupportsImages => true; // pictures of printed questions only: handwriting isn't uploaded
    async Task<JsonNode> Call(string op, string id, string system, string user, string? schema, IReadOnlyList<byte[]>? images, CancellationToken ct)
    {
        if (!Configured) throw new AiException(AiFailure.NotConfigured, "AI marking hasn't been set up yet."); var t = await token(ct) ?? throw new AiException(AiFailure.Unauthorised, "Log in to use AI marking.");
        var m = new HttpRequestMessage(HttpMethod.Post, cfg.SupabaseUrl.TrimEnd('/') + "/functions/v1/ai-gateway") { Content = JsonContent.Create(new JsonObject { ["requestId"] = id, ["operation"] = op, ["system"] = system, ["prompt"] = user, ["schema"] = schema == null ? null : JsonNode.Parse(schema), ["images"] = new JsonArray((images ?? []).Select(b => (JsonNode)Convert.ToBase64String(b)).ToArray()) }) };
        m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t); m.Headers.Add("apikey", cfg.SupabaseAnonKey); var j = await Http.Json(http, m, TimeSpan.FromMinutes(3), ct); if (images is { Count: > 0 } && (int?)j["images"] != images.Count) throw new AiException(AiFailure.BadResponse, "The marking service couldn't see the printed question. Mark this one yourself."); return j;
    }
    public async Task<MarkingReply> MarkAsync(MarkingRequest r, CancellationToken ct) { var j = await Call("mark", r.RequestId, MarkingPrompt.System, MarkingPrompt.User(r), MarkingPrompt.Schema, r.Images, ct); var model = (string?)j["model"] ?? "unknown"; return new(MarkingValidator.Validate((string?)j["text"] ?? "", r.Parts, model), model, (int?)j["inputTokens"] ?? 0, (int?)j["outputTokens"] ?? 0); }
    public async Task<(Question, string)> GenerateAsync(GenerationRequest r, CancellationToken ct) { var j = await Call("generate", r.RequestId, GenerationPrompt.System, GenerationPrompt.User(r), null, null, ct); var model = (string?)j["model"] ?? "unknown"; return (GenerationPrompt.Parse((string?)j["text"] ?? "", r, model), model); }
}
