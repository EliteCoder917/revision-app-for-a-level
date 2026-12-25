// Sandbox only: opens a test top-up. Real payments aren't connected, and both switches are off by default.
import { admin, caller, json } from "../_shared/server.ts";
Deno.serve(async (req) => {
  const user = await caller(req); if (!user) return json(401, { code: "unauthorised" });
  const c = admin(), { data: s } = await c.from("app_settings").select("topups_enabled,sandbox_payments").single();
  if (!s?.topups_enabled || !s.sandbox_payments) return json(403, { code: "payments_disabled", message: "Top-ups are switched off." });
  const { pence } = await req.json().catch(() => ({})); if (!Number.isInteger(pence) || pence < 100 || pence > 2000) return json(400, { code: "bad_amount" });
  const { data, error } = await c.from("checkouts").insert({ user_id: user, pence, provider: "sandbox" }).select("id").single();
  return error ? json(500, { code: "server_error" }) : json(200, { checkoutId: data.id, sandbox: true });
});
