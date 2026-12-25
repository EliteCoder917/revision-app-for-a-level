import { handle } from "../_shared/gateway.ts";
import { caller, db, env, json } from "../_shared/server.ts";
Deno.serve(async (req) => {
  if (req.method !== "POST") return json(405, { code: "method" });
  const user = await caller(req); if (!user) return json(401, { code: "unauthorised", message: "Log in again." });
  let input: unknown; try { input = await req.json(); } catch { return json(400, { code: "bad_request" }); }
  try { const o = await handle(user, input, db(), env); return json(o.status, o.body, o.retryAfter); }
  catch (e) { console.error(e instanceof Error ? e.message : "error"); return json(500, { code: "server_error", message: "Something went wrong." }); } // never logs answers or tokens
});
