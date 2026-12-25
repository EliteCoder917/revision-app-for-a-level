import { createClient } from "npm:@supabase/supabase-js@2";
import type { Db } from "./gateway.ts";
export const env = (n: string) => Deno.env.get(n);
export const admin = () => createClient(env("SUPABASE_URL")!, env("SUPABASE_SERVICE_ROLE_KEY")!, { auth: { persistSession: false } });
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
