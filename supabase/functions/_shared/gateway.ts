// One AI request: check, reserve, call, settle. The caller's identity always comes from the verified session.
import { type Ask, type Env, type Reply, ProviderError, cost, gemini, openAiCompatible, priced } from "./providers.ts";
export type Db = { rpc(name: string, args: Record<string, unknown>): Promise<any>; provider(): Promise<string> };
export type Out = { status: number; body: Record<string, unknown>; retryAfter?: number };
const refuse: Record<string, [number, string]> = {
  not_member: [403, "The group owner needs to approve this account."], provider_disabled: [503, "AI is switched off for this group."], gemini_disabled: [403, "Gemini is switched off for this group."],
  in_progress: [429, "This request is already running."], rate_limited: [429, "Too many requests. Wait a minute."], out_of_allowance: [402, "No requests left today."], spending_limit: [402, "The free requests for this month have run out."], payment_required: [402, "This account pays for its own AI use. Add credit first."], out_of_credit: [402, "Your own credit has run out."],
};

export async function handle(user: string, input: any, db: Db, env: Env, f: typeof fetch = fetch): Promise<Out> {
  const bad = (m: string): Out => ({ status: 400, body: { code: "bad_request", message: m } });
  if (typeof input?.requestId !== "string" || !/^[\w-]{8,100}$/.test(input.requestId)) return bad("requestId is missing.");
  if (!["mark", "generate", "test"].includes(input.operation)) return bad("Unknown operation.");
  if (typeof input.system !== "string" || typeof input.prompt !== "string" || input.system.length > 8000 || input.prompt.length > 60000) return bad("The request is empty or too long.");
  const id = { p_user: user, p_request: input.requestId };
  const r = await db.rpc("reserve_request", { ...id, p_operation: input.operation, p_use_credit: input.useCredit === true && priced(env) });
  if (!r.ok) { const [status, message] = refuse[r.code] ?? [500, "The request was refused."]; return { status, body: { code: r.code, message, nextReset: r.next_reset }, retryAfter: status === 429 ? 20 : undefined }; }
  if (r.replay) return r.text ? { status: 200, body: { text: r.text, model: r.model, inputTokens: r.input_tokens, outputTokens: r.output_tokens, replay: true } } : { status: 410, body: { code: "expired", message: "That reply is no longer stored." } };
  let reply: Reply;
  try { const ask: Ask = { system: input.system, prompt: input.prompt, schema: input.schema ?? undefined }; reply = (await db.provider()) === "gemini" ? await gemini(ask, env, f) : await openAiCompatible(ask, env, f); }
  catch (e) { // failed calls cost nothing
    await db.rpc("release_request", id); const p = e instanceof ProviderError ? e : new ProviderError("provider_error", 502, "The AI provider failed.");
    return { status: p.status, body: { code: p.code, message: p.message }, retryAfter: p.retryAfter };
  }
  await db.rpc("settle_request", { ...id, p_model: reply.model, p_input: reply.inputTokens, p_output: reply.outputTokens, p_cost_micropence: cost(reply, env), p_text: reply.text });
  return { status: 200, body: { ...reply } };
}

/** Checks an HMAC-SHA256 signature over "timestamp.body", no more than five minutes old. */
export async function signed(body: string, header: string | null, secret: string, now = Date.now()): Promise<boolean> {
  const m = /^t=(\d+),v1=([0-9a-f]{64})$/.exec(header ?? ""); if (!m || Math.abs(now / 1000 - Number(m[1])) > 300) return false;
  const k = await crypto.subtle.importKey("raw", new TextEncoder().encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["verify"]);
  return crypto.subtle.verify("HMAC", k, Uint8Array.from(m[2].match(/../g)!, (h) => parseInt(h, 16)), new TextEncoder().encode(`${m[1]}.${body}`));
}
export async function sign(body: string, secret: string, now = Date.now()): Promise<string> {
  const t = Math.floor(now / 1000), k = await crypto.subtle.importKey("raw", new TextEncoder().encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  return `t=${t},v1=${[...new Uint8Array(await crypto.subtle.sign("HMAC", k, new TextEncoder().encode(`${t}.${body}`)))].map((b) => b.toString(16).padStart(2, "0")).join("")}`;
}
