import test from "node:test"; import assert from "node:assert/strict"; import { readFileSync } from "node:fs"; import { PGlite } from "@electric-sql/pglite";
import { handle, sign, signed } from "../functions/_shared/gateway.ts"; import { gemini, openAiCompatible } from "../functions/_shared/providers.ts";
const setup = readFileSync(new URL("../setup.sql", import.meta.url), "utf8");
// The parts of Supabase the setup relies on
const base = `create role anon; create role authenticated; create role service_role bypassrls; create schema auth; create schema storage;
create table auth.users(id uuid primary key default gen_random_uuid(), email text, email_confirmed_at timestamptz);
create function auth.uid() returns uuid language sql stable as $$ select nullif(current_setting('request.jwt.claim.sub', true), '')::uuid $$;
create table storage.buckets(id text primary key, name text, public boolean, file_size_limit bigint); create table storage.objects(id uuid default gen_random_uuid(), bucket_id text, name text); alter table storage.objects enable row level security;
grant usage on schema public, auth, storage to anon, authenticated, service_role; grant select on storage.objects to authenticated; alter default privileges in schema public grant all on tables to anon, authenticated; alter default privileges in schema public grant execute on functions to anon, authenticated;`;
async function fresh(n = 6, budget = 500) {
  const db = new PGlite(); await db.exec(base); await db.exec(setup); const u = [];
  for (let i = 0; i < n; i++) { const { rows } = await db.query("insert into auth.users(email, email_confirmed_at) values($1, now()) returning id", [`u${i}@example.com`]); u.push(rows[0].id); }
  await db.exec(`update public.members set status = 'active'; update public.app_settings set daily_budget = ${budget}, ai_enabled = true, requests_per_minute = 600`); return { db, u };
}
const as = async (db, id, sql, p = []) => { await db.exec(`set role authenticated; set request.jwt.claim.sub = '${id ?? ""}'`); try { return (await db.query(sql, p)).rows; } finally { await db.exec("reset role; reset request.jwt.claim.sub"); } };
const one = async (db, sql, p = []) => Object.values((await db.query(sql, p)).rows[0])[0];
const reserve = (db, u, r, credit = false, at = "2026-05-01T12:00:00Z") => one(db, "select public.reserve_request($1,$2,'mark',$3,$4)", [u, r, credit, at]);
const settle = (db, u, r, c = 0) => one(db, "select public.settle_request($1,$2,'m',10,5,$3,'{\"parts\":[]}')", [u, r, c]);

test("setup can be pasted twice without losing data", async () => { const { db } = await fresh(2); await db.exec(setup); assert.equal(await one(db, "select count(*)::int from public.members"), 2); });
test("first verified account owns the group, later ones wait, unverified ones get nothing", async () => {
  const db = new PGlite(); await db.exec(base); await db.exec(setup); const add = (e, ok) => one(db, "insert into auth.users(email, email_confirmed_at) values($1,$2) returning id", [e, ok ? new Date() : null]);
  const a = await add("a", true), b = await add("b", true), c = await add("c", false); const { rows } = await db.query("select user_id, role, status from public.members order by seq"); assert.deepEqual(rows, [{ user_id: a, role: "owner", status: "active" }, { user_id: b, role: "member", status: "pending" }]);
  await assert.rejects(as(db, c, "select public.push_records('[]')"), /not verified/); await db.query("update auth.users set email_confirmed_at = now() where id = $1", [c]); await as(db, c, "select public.push_records('[]')"); await assert.rejects(as(db, b, "select public.admin_set_member($1,'active')", [b]), /admins only/); await as(db, a, "select public.admin_set_member($1,'active')", [b]); assert.equal(await one(db, "select status from public.members where user_id=$1", [b]), "active");
});
test("six accounts share 500 requests over three days", async () => {
  const { db, u } = await fresh(); const total = {};
  for (const [day, want] of [["2026-05-01", [84, 84, 83, 83, 83, 83]], ["2026-05-02", [83, 83, 84, 84, 83, 83]], ["2026-05-03", [83, 83, 83, 83, 84, 84]]]) {
    await db.query("select private.ensure_day($1)", [day + "T12:00:00Z"]); await db.query("select private.ensure_day($1)", [day + "T13:00:00Z"]); const { rows } = await db.query("select a.user_id, a.units from public.daily_allocations a join public.members m using(user_id) where day=$1 order by m.seq", [day]); assert.deepEqual(rows.map((r) => r.units), want); rows.forEach((r) => (total[r.user_id] = (total[r.user_id] ?? 0) + r.units));
  }
  assert.deepEqual(Object.values(total), [250, 250, 250, 250, 250, 250]); assert.equal((await one(db, "select next_reset from public.daily_snapshots where day='2026-05-01'")).toISOString(), "2026-05-01T23:00:00.000Z"); assert.equal(u.length, 6);
});
test("the last unit can't be spent twice, retries are free and unused units expire", async () => {
  const { db, u } = await fresh(2, 2); const [a, b] = await Promise.all([reserve(db, u[0], "request-a"), reserve(db, u[0], "request-b")]); assert.deepEqual([a.ok, b.ok].sort(), [false, true]); const won = a.ok ? "request-a" : "request-b";
  assert.equal((await reserve(db, u[0], won)).code, "in_progress"); assert.equal(await settle(db, u[0], won), true); assert.equal(await settle(db, u[0], won), false); const again = await reserve(db, u[0], won); assert.equal(again.replay, true); assert.equal(await one(db, "select used from public.daily_allocations where user_id=$1", [u[0]]), 1);
  assert.equal((await reserve(db, u[0], "request-c")).code, "out_of_allowance"); assert.equal((await reserve(db, u[1], "request-d")).ok, true); assert.equal(await one(db, "select public.release_request($1,'request-d')", [u[1]]), true); assert.equal((await reserve(db, u[1], "request-d")).ok, true); assert.equal((await reserve(db, u[0], "request-e", false, "2026-05-02T12:00:00Z")).ok, true); assert.equal(await one(db, "select units from public.daily_allocations where user_id=$1 and day='2026-05-02'", [u[0]]), 1);
  await db.query("update public.members set status='removed' where user_id=$1", [u[1]]); assert.equal((await reserve(db, u[1], "request-f")).code, "not_member");
});
test("£2 top-up then a 3p request leaves £1.97 and touches nobody else", async () => {
  const { db, u } = await fresh(6, 0); await db.exec("update public.app_settings set topups_enabled=true, sandbox_payments=true, monthly_limit_micropence=1000000000"); const ids = []; for (const x of u) ids.push(await one(db, "insert into public.checkouts(user_id,pence,provider) values($1,200,'sandbox') returning id", [x]));
  const pay = (i, ev, p = 200) => one(db, "select public.confirm_checkout($1,$2,$3)", [ids[i], ev, p]); assert.equal(await pay(0, "e0", 999), false); for (let i = 0; i < 6; i++) assert.equal(await pay(i, "e" + i), true); assert.equal(await pay(0, "e0"), false); assert.equal(await pay(0, "other"), false);
  assert.equal((await reserve(db, u[0], "paid-request")).code, "out_of_allowance"); assert.equal((await reserve(db, u[0], "paid-request", true)).source, "credit"); await settle(db, u[0], "paid-request", 3_000_000); const { rows } = await db.query("select balance_micropence::float8/1000000 as p, held_micropence::int h from public.credit_accounts join public.members using(user_id) order by seq"); assert.deepEqual(rows.map((r) => r.p), [197, 200, 200, 200, 200, 200]); assert.equal(rows[0].h, 0);
  await db.exec("update public.app_settings set monthly_limit_micropence=4000000"); assert.equal((await reserve(db, u[1], "over-limit-1", true)).code, "spending_limit");
});
test("students only see their own rows and can't write tables or call server functions", async () => {
  const { db, u } = await fresh(2); await reserve(db, u[0], "request-a"); const rec = (at, state = "active") => JSON.stringify([{ kind: "session", entity: "s1", payload: { state, at }, updated_at: at, deleted: false }]);
  await as(db, u[0], "select public.push_records($1)", [rec("2026-05-01T10:00:00Z")]); assert.equal((await as(db, u[0], "select * from public.sync_records")).length, 1); assert.equal((await as(db, u[1], "select * from public.sync_records")).length, 0); assert.equal((await as(db, u[1], "select * from public.usage_ledger")).length, 0); assert.equal((await as(db, u[1], "select * from public.members")).length, 1);
  for (const q of ["update public.daily_allocations set units=999", "insert into public.sync_records values(auth.uid(),'draft','x','{}',now(),false,1)", "select * from public.app_settings", "select public.reserve_request(auth.uid(),'aaaaaaaaa','mark')", "select public.confirm_checkout(gen_random_uuid(),'x',200)", "select private.ensure_day(now())", "select * from private.ai_results", "update public.members set role='owner'"]) await assert.rejects(as(db, u[1], q), /permission denied/, q);
  await assert.rejects(as(db, null, "select public.my_usage()"), /not verified/); const mine = (await as(db, u[0], "select public.my_usage() j"))[0].j; assert.equal(mine.limit > 0, true); assert.equal(mine.lines.length, 1);
});
test("sync keeps newest edits, append-only attempts and finished papers", async () => {
  const { db, u } = await fresh(1); const push = (r) => as(db, u[0], "select public.push_records($1) n", [JSON.stringify([r])]).then((x) => x[0].n); const S = (at, state) => ({ kind: "session", entity: "s", payload: { state }, updated_at: at }); assert.equal(await push(S("2026-05-01T10:00:00Z", "finished")), 1); assert.equal(await push(S("2026-05-01T09:00:00Z", "active")), 0); assert.equal(await push(S("2026-05-01T11:00:00Z", "active")), 0);
  const R = (v) => ({ kind: "result", entity: "r", payload: { v }, updated_at: "2026-05-01T10:00:00Z" }); assert.equal(await push(R(1)), 1); assert.equal(await push(R(2)), 0); assert.equal((await as(db, u[0], "select payload->>'v' v from public.sync_records where kind='result'"))[0].v, "1");
});
test("Gemini stays off unless both the server and the database allow it", async () => {
  const { db, u } = await fresh(1); await db.exec("update public.app_settings set ai_provider='gemini'"); assert.equal((await reserve(db, u[0], "request-a")).code, "gemini_disabled"); await assert.rejects(gemini({ system: "s", prompt: "p" }, () => undefined), (e) => e.code === "gemini_disabled");
  let sent; const env = (n) => ({ ALLOW_GEMINI: "true", GEMINI_API_KEY: "test-key" })[n]; const r = await gemini({ system: "s", prompt: "p", schema: { type: "object" } }, env, async (url, i) => { sent = { url, h: i.headers, b: JSON.parse(i.body) }; return Response.json({ candidates: [{ content: { parts: [{ text: "{}" }] }, finishReason: "STOP" }], usageMetadata: { promptTokenCount: 7, candidatesTokenCount: 3 } }); });
  assert.match(sent.url, /models\/gemini-3\.5-flash-lite:generateContent$/); assert.equal(sent.h["x-goog-api-key"], "test-key"); assert.ok(!sent.url.includes("test-key")); assert.equal(sent.b.generationConfig.responseMimeType, "application/json"); assert.deepEqual([r.text, r.inputTokens, r.outputTokens], ["{}", 7, 3]);
});
test("gateway charges once, releases failures and replays stored replies", async () => {
  const { db, u } = await fresh(1, 5); const d = { rpc: (n, a) => one(db, `select public.${n}(${Object.keys(a).map((k, i) => `${k} => $${i + 1}`).join(",")})`, Object.values(a)), provider: async () => "openai_compatible" }; const env = (n) => ({ AI_BASE_URL: "https://model.example/v1", AI_MODEL: "local", AI_API_KEY: "k" })[n]; let calls = 0; const ok = async () => { calls++; return Response.json({ choices: [{ message: { content: "{\"parts\":[]}" } }], usage: { prompt_tokens: 5, completion_tokens: 2 } }); }; const input = { requestId: "abcdefgh", operation: "mark", system: "s", prompt: "p" }; const used = () => one(db, "select used from public.daily_allocations");
  let o = await handle(u[0], input, d, env, async () => new Response("no", { status: 500 })); assert.deepEqual([o.status, o.body.code, await used()], [502, "provider_error", 0]); o = await handle(u[0], input, d, env, async () => new Response("", { status: 429, headers: { "retry-after": "9" } })); assert.deepEqual([o.status, o.retryAfter], [429, 9]);
  o = await handle(u[0], input, d, env, ok); assert.equal(o.status, 200); o = await handle(u[0], input, d, env, ok); assert.deepEqual([o.body.replay, calls, await used()], [true, 1, 1]); assert.equal((await handle(u[0], { ...input, requestId: "x" }, d, env, ok)).status, 400); await assert.rejects(openAiCompatible({ system: "", prompt: "" }, (n) => ({ AI_BASE_URL: "http://x", AI_MODEL: "m", AI_API_KEY: "k" })[n]), (e) => e.code === "not_configured");
});
test("payment signatures", async () => { const b = '{"type":"checkout.paid"}', h = await sign(b, "secret"); assert.equal(await signed(b, h, "secret"), true); assert.equal(await signed(b + " ", h, "secret"), false); assert.equal(await signed(b, h, "wrong"), false); assert.equal(await signed(b, await sign(b, "secret", Date.now() - 600000), "secret"), false); assert.equal(await signed(b, null, "secret"), false); });
