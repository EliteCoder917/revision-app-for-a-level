// Credits an account only after a signed confirmation. Deploy with --no-verify-jwt: the signature is the check.
import { signed } from "../_shared/gateway.ts";
import { admin, env, json } from "../_shared/server.ts";
Deno.serve(async (req) => {
  const body = await req.text(), secret = env("PAYMENT_WEBHOOK_SECRET");
  if (!secret || !(await signed(body, req.headers.get("x-signature"), secret))) return json(401, { code: "bad_signature" });
  const e = JSON.parse(body); if (e.type !== "checkout.paid") return json(200, { ignored: true });
  const { data, error } = await admin().rpc("confirm_checkout", { p_checkout: e.checkoutId, p_event: e.eventId, p_pence: e.pence });
  return error ? json(500, { code: "server_error" }) : json(200, { credited: data });
});
