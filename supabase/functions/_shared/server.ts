import { createClient } from "npm:@supabase/supabase-js@2";
import type { Db } from "./gateway.ts";
export const env = (n: string) => Deno.env.get(n);
/** Supabase supplies these itself. The older service_role key is only a fallback, because it's being retired in 2027. */
const secret = () => { try { return JSON.parse(env("SUPABASE_SECRET_KEYS") ?? "{}").default ?? env("SUPABASE_SERVICE_ROLE_KEY")!; } catch { return env("SUPABASE_SERVICE_ROLE_KEY")!; } };
export const admin = () => createClient(env("SUPABASE_URL")!, secret(), { auth: { persistSession: false } });
export const json = (status: number, body: unknown, retryAfter?: number) => new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", ...(retryAfter ? { "retry-after": String(retryAfter) } : {}) } });
/** The account comes from the session token, never from the request body. */
export async function caller(req: Request): Promise<string | null> {
  const t = req.headers.get("authorization")?.replace(/^Bearer /, ""); if (!t) return null;
  const { data, error } = await admin().auth.getUser(t); return error || !data.user?.email_confirmed_at ? null : data.user.id;
}
export function db(): Db {
  const c = admin();
  return { async rpc(name, args) { const { data, error } = await c.rpc(name, args); if (error) throw new Error(`${name} failed`); return data; }, async provider() { const { data } = await c.from("app_settings").select("ai_provider").single(); return data?.ai_provider ?? "openai_compatible"; } };
}
