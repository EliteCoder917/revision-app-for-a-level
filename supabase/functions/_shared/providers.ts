// AI providers. Runtime-neutral, so the same code runs in Supabase and in the tests.
export type Reply = { text: string; model: string; inputTokens: number; outputTokens: number };
export type Ask = { system: string; prompt: string; schema?: unknown; images?: string[] };
export type Env = (name: string) => string | undefined;
export class ProviderError extends Error {
  code: string; status: number; retryAfter?: number;
  constructor(code: string, status: number, message: string, retryAfter?: number) { super(message); this.code = code; this.status = status; this.retryAfter = retryAfter; }
}

async function send(url: string, init: RequestInit, timeoutMs: number, f: typeof fetch): Promise<any> {
  let r: Response;
  try { r = await f(url, { ...init, redirect: "error", signal: AbortSignal.timeout(timeoutMs) }); }
  catch (e) { throw new ProviderError(e instanceof DOMException && e.name === "TimeoutError" ? "timeout" : "unreachable", 502, "The AI provider didn't answer."); }
  if (r.status === 429 && /PerDay/i.test(await r.clone().text())) throw new ProviderError("free_limit", 402, "Today's free AI marking has been used up.");
  if (r.status === 429) throw new ProviderError("provider_busy", 429, "The AI provider is at its limit.", Number(r.headers.get("retry-after")) || 30);
  if (!r.ok) throw new ProviderError("provider_error", 502, `The AI provider returned ${r.status}.`);
  try { return await r.json(); } catch { throw new ProviderError("bad_reply", 502, "The AI provider sent an unreadable reply."); }
}

/** LM Studio, Ollama or another OpenAI-compatible server behind an https gateway. */
export async function openAiCompatible(ask: Ask, env: Env, f: typeof fetch = fetch): Promise<Reply> {
  const base = env("AI_BASE_URL"), model = env("AI_MODEL"), key = env("AI_API_KEY");
  if (!base || !model || !key) throw new ProviderError("not_configured", 503, "Set AI_BASE_URL, AI_MODEL and AI_API_KEY.");
  if (new URL(base).protocol !== "https:") throw new ProviderError("not_configured", 503, "AI_BASE_URL must use https.");
  const headers: Record<string, string> = { "content-type": "application/json", authorization: `Bearer ${key}` };
  if (env("CF_ACCESS_CLIENT_ID")) { headers["CF-Access-Client-Id"] = env("CF_ACCESS_CLIENT_ID")!; headers["CF-Access-Client-Secret"] = env("CF_ACCESS_CLIENT_SECRET") ?? ""; }
  const j = await send(base.replace(/\/+$/, "") + "/chat/completions", { method: "POST", headers, body: JSON.stringify({
    model, temperature: 0, messages: [{ role: "system", content: ask.system }, { role: "user", content: ask.prompt }],
    response_format: ask.schema ? { type: "json_schema", json_schema: { name: "reply", schema: ask.schema } } : { type: "json_object" },
  }) }, Number(env("AI_TIMEOUT_MS")) || 120000, f);
  const text = j?.choices?.[0]?.message?.content;
  if (typeof text !== "string" || !text) throw new ProviderError("bad_reply", 502, "The AI provider sent an empty reply.");
  return { text, model: j.model ?? model, inputTokens: j.usage?.prompt_tokens ?? 0, outputTokens: j.usage?.completion_tokens ?? 0 };
}

/** Limits what one request can cost. With the longest prompt allowed, it stays below the credit held for a request. */
export const MAX_OUTPUT = 8192;

/** Google Gemini over REST. ALLOW_GEMINI=true here and allow_gemini in the database both have to be on, so either one switches it off. */
export async function gemini(ask: Ask, env: Env, f: typeof fetch = fetch): Promise<Reply> {
  if (env("ALLOW_GEMINI") !== "true") throw new ProviderError("gemini_disabled", 403, "Gemini is switched off at the moment.");
  const key = env("GEMINI_API_KEY"), model = env("GEMINI_MODEL") || "gemini-3.5-flash-lite";
  if (!key) throw new ProviderError("not_configured", 503, "Set GEMINI_API_KEY.");
  const j = await send(`https://generativelanguage.googleapis.com/v1beta/models/${encodeURIComponent(model)}:generateContent`, { method: "POST", headers: { "content-type": "application/json", "x-goog-api-key": key }, body: JSON.stringify({
    systemInstruction: { parts: [{ text: ask.system }] }, contents: [{ role: "user", parts: [{ text: ask.prompt }, ...(ask.images ?? []).map((data) => ({ inlineData: { mimeType: "image/png", data } }))] }],
    generationConfig: { temperature: 0, maxOutputTokens: MAX_OUTPUT, thinkingConfig: { thinkingLevel: "low" }, responseMimeType: "application/json", ...(ask.schema ? { responseJsonSchema: ask.schema } : {}) },
  }) }, Number(env("AI_TIMEOUT_MS")) || 120000, f);
  const c = j?.candidates?.[0], text = (c?.content?.parts ?? []).filter((p: any) => !p.thought).map((p: any) => p.text ?? "").join("");
  if (!text || (c.finishReason && c.finishReason !== "STOP")) throw new ProviderError("bad_reply", 502, "Gemini didn't return a complete reply.");
  const u = j.usageMetadata ?? {};
  return { text, model: j.modelVersion ?? model, inputTokens: u.promptTokenCount ?? 0, outputTokens: (u.candidatesTokenCount ?? 0) + (u.thoughtsTokenCount ?? 0) };
}

/** Credit can only be spent when both prices are set, so paid use is always charged. */
export const priced = (env: Env) => Number(env("AI_PRICE_INPUT")) > 0 && Number(env("AI_PRICE_OUTPUT")) > 0;

/** Cost in micropence from prices you set, in pence per million tokens. Nothing is assumed when prices are missing. */
export function cost(r: Reply, env: Env): number {
  const p = (n: string) => Math.max(0, Number(env(n)) || 0);
  return Math.ceil(r.inputTokens * p("AI_PRICE_INPUT") + r.outputTokens * p("AI_PRICE_OUTPUT"));
}
