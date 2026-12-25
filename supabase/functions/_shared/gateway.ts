// One AI request: check, reserve, call, settle. The caller's identity always comes from the verified session.
import { type Ask, type Env, type Reply, ProviderError, cost, gemini, openAiCompatible } from "./providers.ts";
export type Db = { rpc(name: string, args: Record<string, unknown>): Promise<any>; provider(): Promise<string> };
export type Out = { status: number; body: Record<string, unknown>; retryAfter?: number };
const refuse: Record<string, [number, string]> = {
  not_member: [403, "This account hasn't been approved for AI marking."], provider_disabled: [503, "AI marking is switched off at the moment."], gemini_disabled: [403, "Gemini is switched off at the moment."],
  in_progress: [429, "This request is already running."], rate_limited: [429, "Too many requests. Wait a minute."], out_of_allowance: [402, "No requests left today."], spending_limit: [402, "The free requests for this month have run out."], free_limit: [402, "Today's free AI marking has been used up."],
};

export async function handle(user: string, input: any, db: Db, env: Env, f: typeof fetch = fetch): Promise<Out> {
  const bad = (m: string): Out => ({ status: 400, body: { code: "bad_request", message: m } });
  if (typeof input?.requestId !== "string" || !/^[\w-]{8,100}$/.test(input.requestId)) return bad("requestId is missing.");
  if (!["mark", "generate", "test"].includes(input.operation)) return bad("Unknown operation.");
  if (typeof input.system !== "string" || typeof input.prompt !== "string" || input.system.length > 8000 || input.prompt.length > 60000) return bad("The request is empty or too long.");
  const images: unknown = input.images ?? []; // pictures of a printed question, as base64 PNG
  if (!Array.isArray(images) || images.length > 6 || images.some((x) => typeof x !== "string" || !x.startsWith("iVBORw0KGgo") || !/^[A-Za-z0-9+/=]+$/.test(x)) || images.reduce((n, x) => n + x.length, 0) > 6_000_000) return bad("The pictures can't be used.");
  const id = { p_user: user, p_request: input.requestId };
  const r = await db.rpc("reserve_request", { ...id, p_operation: input.operation, p_use_credit: false });
  if (!r.ok) { const [status, message] = refuse[r.code] ?? [500, "The request was refused."]; return { status, body: { code: r.code, message, nextReset: r.next_reset }, retryAfter: status === 429 ? 20 : undefined }; }
  if (r.replay) return r.text ? { status: 200, body: { text: r.text, model: r.model, inputTokens: r.input_tokens, outputTokens: r.output_tokens, images: images.length, replay: true } } : { status: 410, body: { code: "expired", message: "That reply is no longer stored." } };
  let reply: Reply;
  try { const ask: Ask = { system: input.system, prompt: input.prompt, schema: input.schema ?? undefined, images }; if (images.length && (await db.provider()) !== "gemini") throw new ProviderError("no_pictures", 400, "This AI can't read pictures."); reply = (await db.provider()) === "gemini" ? await gemini(ask, env, f) : await openAiCompatible(ask, env, f); }
  catch (e) { // failed calls cost nothing
    await db.rpc("release_request", id); if (e instanceof ProviderError && e.code === "free_limit") await db.rpc("close_day", {});
    const p = e instanceof ProviderError ? e : new ProviderError("provider_error", 502, "The AI provider failed.");
    return { status: p.status, body: { code: p.code, message: p.message }, retryAfter: p.retryAfter };
  }
  await db.rpc("settle_request", { ...id, p_model: reply.model, p_input: reply.inputTokens, p_output: reply.outputTokens, p_cost_micropence: cost(reply, env), p_text: reply.text });
  return { status: 200, body: { ...reply, images: images.length } };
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
