-- Daily AI allowance, usage ledger and personal credit. 1p = 1,000,000 micropence.
-- Credit belongs to one account. Every row carries that account's ID, and nothing moves credit between accounts.
create table if not exists public.daily_snapshots (day date primary key, budget integer not null, members integer not null, next_reset timestamptz not null, created_at timestamptz not null default now());
create table if not exists public.daily_allocations (
  day date not null references public.daily_snapshots (day) on delete cascade, user_id uuid not null references auth.users (id) on delete cascade,
  units integer not null check (units >= 0), reserved integer not null default 0 check (reserved >= 0), used integer not null default 0 check (used >= 0),
  primary key (day, user_id), check (used + reserved <= units)
);
create table if not exists public.credit_accounts (user_id uuid primary key references auth.users (id) on delete cascade, balance_micropence bigint not null default 0, held_micropence bigint not null default 0 check (held_micropence >= 0), check (balance_micropence >= held_micropence));
create table if not exists public.credit_ledger (id bigint generated always as identity primary key, user_id uuid not null references auth.users (id) on delete cascade, kind text not null check (kind in ('topup', 'usage', 'refund')), amount_micropence bigint not null, reference text not null, created_at timestamptz not null default now(), unique (kind, reference));
create table if not exists public.checkouts (id uuid primary key default gen_random_uuid(), user_id uuid not null references auth.users (id) on delete cascade, pence integer not null check (pence between 100 and 2000), provider text not null, status text not null default 'open' check (status in ('open', 'paid', 'cancelled')), created_at timestamptz not null default now());
create table if not exists public.usage_ledger (
  id uuid primary key default gen_random_uuid(), user_id uuid not null references auth.users (id) on delete cascade, request_id text not null check (length(request_id) between 8 and 100),
  day date not null, operation text not null check (operation in ('mark', 'generate', 'test')), source text not null check (source in ('free', 'credit')), status text not null check (status in ('reserved', 'settled', 'released')),
  units integer not null default 1, hold_micropence bigint not null default 0, model text, input_tokens integer, output_tokens integer, cost_micropence bigint not null default 0,
  created_at timestamptz not null default now(), settled_at timestamptz, unique (user_id, request_id)
);
create index if not exists usage_recent on public.usage_ledger (user_id, created_at desc);
create table if not exists private.ai_results (usage_id uuid primary key references public.usage_ledger (id) on delete cascade, body text not null, created_at timestamptz not null default now());

create or replace function private.day_of(p_now timestamptz) returns date language sql stable security definer set search_path = '' as
$$ select ((p_now at time zone s.reset_zone) - s.reset_time)::date from public.app_settings s $$;

-- Splits the budget equally and rotates the remainder, starting after the last person who received one.
create or replace function private.ensure_day(p_now timestamptz default now()) returns date language plpgsql security definer set search_path = '' as $$
declare s public.app_settings; d date := private.day_of(p_now); n integer; start_at integer; extra integer; last_seq bigint;
begin
  if exists (select 1 from public.daily_snapshots where day = d) then return d; end if;
  perform pg_advisory_xact_lock(7002);
  if exists (select 1 from public.daily_snapshots where day = d) then return d; end if;
  select * into s from public.app_settings for update;
  create temporary table if not exists pg_temp.revise_m (i integer, user_id uuid, seq bigint) on commit drop;
  truncate pg_temp.revise_m;
  insert into pg_temp.revise_m select (row_number() over (order by m.seq) - 1)::integer, m.user_id, m.seq from public.members m where private.is_active(m.user_id);
  select count(*) into n from pg_temp.revise_m;
  insert into public.daily_snapshots (day, budget, members, next_reset) values (d, s.daily_budget, n, ((d + 1) + s.reset_time) at time zone s.reset_zone);
  if n = 0 then return d; end if;
  extra := s.daily_budget % n;
  select coalesce(min(i), 0) into start_at from pg_temp.revise_m where seq > s.last_remainder_seq;
  insert into public.daily_allocations (day, user_id, units) select d, user_id, s.daily_budget / n + case when ((i - start_at + n) % n) < extra then 1 else 0 end from pg_temp.revise_m;
  if extra > 0 then
    select seq into last_seq from pg_temp.revise_m where i = (start_at + extra - 1) % n;
    update public.app_settings set last_remainder_seq = last_seq;
  end if;
  return d;
end $$;

-- Server only. Reserves one unit before the provider is called. Repeating a request ID never costs more.
create or replace function public.reserve_request(p_user uuid, p_request text, p_operation text, p_use_credit boolean default false, p_now timestamptz default now()) returns jsonb language plpgsql security definer set search_path = '' as $$
declare s public.app_settings; d date; u public.usage_ledger; src text; cached text; nr timestamptz; capped boolean;
begin
  select * into s from public.app_settings;
  if not private.is_active(p_user) then return jsonb_build_object('ok', false, 'code', 'not_member'); end if;
  if not s.ai_enabled then return jsonb_build_object('ok', false, 'code', 'provider_disabled'); end if;
  if s.ai_provider = 'gemini' and not s.allow_gemini then return jsonb_build_object('ok', false, 'code', 'gemini_disabled'); end if;
  d := private.ensure_day(p_now); select next_reset into nr from public.daily_snapshots where day = d;
  perform pg_advisory_xact_lock(hashtextextended(p_user::text, 2));
  select * into u from public.usage_ledger where user_id = p_user and request_id = p_request for update;
  if found then
    if u.status = 'settled' then select body into cached from private.ai_results where usage_id = u.id; return jsonb_build_object('ok', true, 'replay', true, 'text', cached, 'model', u.model, 'input_tokens', u.input_tokens, 'output_tokens', u.output_tokens); end if;
    if u.status = 'reserved' and u.created_at > p_now - interval '5 minutes' then return jsonb_build_object('ok', false, 'code', 'in_progress'); end if;
    if u.status = 'reserved' then perform public.release_request(p_user, p_request); end if;
  end if;
  if (select count(*) from public.usage_ledger where user_id = p_user and created_at > p_now - interval '1 minute' and request_id <> p_request) >= s.requests_per_minute then return jsonb_build_object('ok', false, 'code', 'rate_limited'); end if;
  -- The owner's monthly limit only covers free requests. It never stops anyone spending credit they paid for.
  capped := s.monthly_limit_micropence > 0 and coalesce((select sum(cost_micropence) from public.usage_ledger where source = 'free' and status = 'settled' and created_at >= date_trunc('month', p_now)), 0) >= s.monthly_limit_micropence;
  if not capped then update public.daily_allocations set reserved = reserved + 1 where day = d and user_id = p_user and used + reserved < units; end if;
  if not capped and found then src := 'free';
  elsif p_use_credit then -- only this person's own balance is ever looked at or reduced
    update public.credit_accounts set held_micropence = held_micropence + s.hold_micropence where user_id = p_user and balance_micropence - held_micropence >= s.hold_micropence;
    if not found then return jsonb_build_object('ok', false, 'code', 'out_of_credit', 'next_reset', nr); end if;
    src := 'credit';
  else return jsonb_build_object('ok', false, 'code', case when capped then 'spending_limit' else 'out_of_allowance' end, 'next_reset', nr); end if;
  insert into public.usage_ledger (user_id, request_id, day, operation, source, status, hold_micropence, created_at) values (p_user, p_request, d, p_operation, src, 'reserved', case when src = 'credit' then s.hold_micropence else 0 end, p_now)
  on conflict (user_id, request_id) do update set day = excluded.day, source = excluded.source, status = 'reserved', hold_micropence = excluded.hold_micropence, created_at = excluded.created_at;
  return jsonb_build_object('ok', true, 'replay', false, 'source', src);
end $$;

create or replace function public.settle_request(p_user uuid, p_request text, p_model text, p_input integer, p_output integer, p_cost_micropence bigint, p_text text) returns boolean language plpgsql security definer set search_path = '' as $$
declare u public.usage_ledger; charge bigint;
begin
  select * into u from public.usage_ledger where user_id = p_user and request_id = p_request for update;
  if not found or u.status <> 'reserved' then return false; end if;
  charge := greatest(0, coalesce(p_cost_micropence, 0));
  if u.source = 'free' then update public.daily_allocations set reserved = reserved - 1, used = used + 1 where day = u.day and user_id = p_user;
  else
    charge := least(charge, u.hold_micropence); -- never more than was held with consent
    update public.credit_accounts set held_micropence = held_micropence - u.hold_micropence, balance_micropence = balance_micropence - charge where user_id = p_user;
    insert into public.credit_ledger (user_id, kind, amount_micropence, reference) values (p_user, 'usage', -charge, u.id::text) on conflict do nothing;
  end if;
  update public.usage_ledger set status = 'settled', model = p_model, input_tokens = p_input, output_tokens = p_output, cost_micropence = charge, settled_at = now() where id = u.id;
  insert into private.ai_results (usage_id, body) values (u.id, p_text) on conflict (usage_id) do nothing;
  delete from private.ai_results where created_at < now() - interval '2 days';
  return true;
end $$;

create or replace function public.release_request(p_user uuid, p_request text) returns boolean language plpgsql security definer set search_path = '' as $$
declare u public.usage_ledger;
begin
  select * into u from public.usage_ledger where user_id = p_user and request_id = p_request for update;
  if not found or u.status <> 'reserved' then return false; end if;
  if u.source = 'free' then update public.daily_allocations set reserved = reserved - 1 where day = u.day and user_id = p_user;
  else update public.credit_accounts set held_micropence = held_micropence - u.hold_micropence where user_id = p_user; end if;
  update public.usage_ledger set status = 'released', hold_micropence = 0, settled_at = now() where id = u.id;
  return true;
end $$;

-- Server only. Credits the account that opened the checkout, once per payment.
create or replace function public.confirm_checkout(p_checkout uuid, p_event text, p_pence integer) returns boolean language plpgsql security definer set search_path = '' as $$
declare c public.checkouts; s public.app_settings;
begin
  select * into s from public.app_settings; select * into c from public.checkouts where id = p_checkout for update;
  if not found or not s.topups_enabled or c.pence <> p_pence or (c.provider = 'sandbox' and not s.sandbox_payments) then return false; end if;
  if c.status = 'paid' then return false; end if;
  insert into public.credit_ledger (user_id, kind, amount_micropence, reference) values (c.user_id, 'topup', c.pence::bigint * 1000000, p_event) on conflict (kind, reference) do nothing;
  if not found then return false; end if;
  insert into public.credit_accounts as a (user_id, balance_micropence) values (c.user_id, c.pence::bigint * 1000000) on conflict (user_id) do update set balance_micropence = a.balance_micropence + excluded.balance_micropence;
  update public.checkouts set status = 'paid' where id = c.id;
  return true;
end $$;

-- Owner or admin records money received outside the app, such as a bank transfer. A negative amount corrects a mistake or records a refund.
create or replace function public.admin_add_credit(p_user uuid, p_pence integer, p_reference text) returns bigint language plpgsql security definer set search_path = '' as $$
declare left_over bigint;
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  if p_pence is null or p_pence = 0 or abs(p_pence) > 20000 then raise exception 'enter an amount up to £200'; end if;
  if length(coalesce(trim(p_reference), '')) < 3 then raise exception 'add a reference'; end if;
  if not exists (select 1 from public.members where user_id = p_user) then raise exception 'unknown member'; end if;
  insert into public.credit_ledger (user_id, kind, amount_micropence, reference) values (p_user, case when p_pence > 0 then 'topup' else 'refund' end, p_pence::bigint * 1000000, 'manual:' || trim(p_reference)) on conflict (kind, reference) do nothing;
  if not found then raise exception 'that reference has already been used'; end if;
  insert into public.credit_accounts (user_id) values (p_user) on conflict (user_id) do nothing;
  update public.credit_accounts set balance_micropence = balance_micropence + p_pence::bigint * 1000000 where user_id = p_user and balance_micropence + p_pence::bigint * 1000000 >= held_micropence returning balance_micropence into left_over;
  if not found then raise exception 'that is more than they have left'; end if;
  return left_over / 1000000;
end $$;

create or replace function public.my_usage() returns jsonb language plpgsql security definer set search_path = '' as $$
declare me uuid := auth.uid(); d date; a public.daily_allocations; s public.app_settings; m public.members;
begin
  if me is null or not private.verified(me) then raise exception 'not verified' using errcode = '42501'; end if;
  d := private.ensure_day(); select * into s from public.app_settings; select * into m from public.members where user_id = me; select * into a from public.daily_allocations where day = d and user_id = me;
  return jsonb_build_object('used', coalesce(a.used + a.reserved, 0), 'limit', coalesce(a.units, 0), 'next_reset', (select next_reset from public.daily_snapshots where day = d),
    'credit_micropence', coalesce((select balance_micropence - held_micropence from public.credit_accounts where user_id = me), 0),
    'ai_enabled', s.ai_enabled and coalesce(m.status = 'active', false) and (s.ai_provider <> 'gemini' or s.allow_gemini), 'topups_enabled', s.topups_enabled, 'spent_micropence', coalesce((select -sum(amount_micropence) from public.credit_ledger where user_id = me and kind = 'usage'), 0), 'status', m.status, 'role', m.role,
    'lines', coalesce((select jsonb_agg(x) from (select created_at as at, operation, coalesce(model, '') as model, status, case when source = 'free' and status = 'settled' then units else 0 end as units, case when source = 'credit' then cost_micropence else 0 end as cost_micropence from public.usage_ledger where user_id = me order by created_at desc limit 40) x), '[]'::jsonb));
end $$;
