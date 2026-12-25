-- Revise: complete database setup. Paste all of this into the Supabase SQL editor and press Run.
-- Built from supabase/migrations by build_setup.py. Safe to run again: it keeps existing data.

begin;

-- ===== 20261224000100_accounts_and_sync.sql =====
-- Accounts, group membership and private progress sync.
create schema if not exists private;
revoke all on schema private from public, anon, authenticated;

create table if not exists public.app_settings (
  id boolean primary key default true check (id),
  daily_budget integer not null default 60 check (daily_budget between 0 and 100000),
  reset_time time not null default '00:00',
  reset_zone text not null default 'Europe/London',
  ai_enabled boolean not null default false,
  ai_provider text not null default 'gemini' check (ai_provider in ('openai_compatible', 'gemini')),
  -- A second switch for Gemini. The server also needs ALLOW_GEMINI=true. Everyone using it must be 18 or over.
  allow_gemini boolean not null default true,
  topups_enabled boolean not null default false,
  sandbox_payments boolean not null default false,
  requests_per_minute integer not null default 6 check (requests_per_minute between 1 and 600),
  monthly_limit_micropence bigint not null default 0 check (monthly_limit_micropence >= 0), -- the most the owner will spend on everyone's free requests each month; 0 means no limit
  hold_micropence bigint not null default 5000000 check (hold_micropence > 0), -- set aside from the payer's own credit while a request runs
  last_remainder_seq bigint not null default 0
);
insert into public.app_settings (id) values (true) on conflict do nothing;

create table if not exists public.members (
  user_id uuid primary key references auth.users (id) on delete cascade,
  seq bigint generated always as identity unique,
  role text not null default 'member' check (role in ('owner', 'admin', 'member')),
  status text not null default 'pending' check (status in ('pending', 'active', 'removed')),
  joined_at timestamptz not null default now()
);

create table if not exists public.sync_records (
  user_id uuid not null references auth.users (id) on delete cascade,
  kind text not null check (kind in ('course', 'session', 'draft', 'submission', 'result', 'bookmark')),
  entity text not null check (length(entity) between 1 and 300),
  payload jsonb not null,
  updated_at timestamptz not null,
  deleted boolean not null default false,
  seq bigint not null,
  primary key (user_id, kind, entity)
);
create sequence if not exists private.sync_seq;
create index if not exists sync_records_pull on public.sync_records (user_id, seq);

create or replace function private.verified(p_user uuid) returns boolean language sql stable security definer set search_path = '' as
$$ select exists (select 1 from auth.users u where u.id = p_user and u.email_confirmed_at is not null)
     and not exists (select 1 from public.members m where m.user_id = p_user and m.status = 'removed') $$;
create or replace function private.is_active(p_user uuid) returns boolean language sql stable security definer set search_path = '' as
$$ select private.verified(p_user) and exists (select 1 from public.members m where m.user_id = p_user and m.status = 'active') $$;
create or replace function private.is_admin(p_user uuid) returns boolean language sql stable security definer set search_path = '' as
$$ select private.is_active(p_user) and exists (select 1 from public.members m where m.user_id = p_user and m.role in ('owner', 'admin')) $$;

-- The first verified account becomes the owner. Everyone else waits for the owner to approve them.
create or replace function private.on_verified() returns trigger language plpgsql security definer set search_path = '' as $$
begin
  if new.email_confirmed_at is null then return new; end if;
  perform pg_advisory_xact_lock(7001);
  insert into public.members (user_id, role, status)
  select new.id, case when exists (select 1 from public.members where role = 'owner') then 'member' else 'owner' end,
                 case when exists (select 1 from public.members where role = 'owner') then 'pending' else 'active' end
  on conflict (user_id) do nothing;
  return new;
end $$;
drop trigger if exists revise_verified on auth.users;
create trigger revise_verified after insert or update of email_confirmed_at on auth.users for each row execute function private.on_verified();

-- Uploads go through this function. Attempts and marks are append-only; editable records keep the newest edit.
create or replace function public.push_records(records jsonb) returns integer language plpgsql security definer set search_path = '' as $$
declare u uuid := auth.uid(); r jsonb; n integer := 0; c integer; k text; at timestamptz;
begin
  if u is null or not private.verified(u) then raise exception 'not verified' using errcode = '42501'; end if;
  if jsonb_typeof(records) <> 'array' or jsonb_array_length(records) > 500 then raise exception 'send up to 500 records'; end if;
  perform pg_advisory_xact_lock(hashtextextended(u::text, 1)); -- one writer per account keeps seq in commit order
  if (select count(*) from public.sync_records where user_id = u) > 300000 then raise exception 'storage limit reached'; end if;
  for r in select * from jsonb_array_elements(records) loop
    if pg_column_size(r) > 2000000 then raise exception 'record too large'; end if;
    k := r ->> 'kind'; at := least((r ->> 'updated_at')::timestamptz, now() + interval '5 minutes');
    if k in ('submission', 'result') then
      insert into public.sync_records values (u, k, r ->> 'entity', r -> 'payload', at, false, nextval('private.sync_seq')) on conflict do nothing;
    else
      insert into public.sync_records as s values (u, k, r ->> 'entity', r -> 'payload', at, coalesce((r ->> 'deleted')::boolean, false), nextval('private.sync_seq'))
      on conflict (user_id, kind, entity) do update set payload = excluded.payload, updated_at = excluded.updated_at, deleted = excluded.deleted, seq = excluded.seq
      where excluded.updated_at > s.updated_at and not (s.kind = 'session' and s.payload ->> 'state' = 'finished' and excluded.payload ->> 'state' is distinct from 'finished');
    end if;
    get diagnostics c = row_count; n := n + c;
  end loop;
  return n;
end $$;

-- ===== 20261224000200_allowance_and_usage.sql =====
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

-- ===== 20261224000300_admin_packs_and_security.sql =====
-- Owner controls, shared packs and row-level security.
create table if not exists public.resource_packs (
  id text primary key, version text not null, title text not null, course_key text not null, path text not null unique, sha256 text not null check (length(sha256) = 64), bytes bigint not null,
  licence text not null check (length(licence) > 3), may_share boolean not null default false, updated_at timestamptz not null default now()
);

create or replace function public.admin_group() returns jsonb language plpgsql security definer set search_path = '' as $$
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  return jsonb_build_object('settings', (select to_jsonb(s) - 'id' - 'last_remainder_seq' from public.app_settings s),
    'members', (select coalesce(jsonb_agg(jsonb_build_object('user_id', m.user_id, 'email', u.email, 'role', m.role, 'status', m.status, 'joined_at', m.joined_at, 'credit_micropence', coalesce(c.balance_micropence - c.held_micropence, 0)) order by m.seq), '[]'::jsonb) from public.members m join auth.users u on u.id = m.user_id left join public.credit_accounts c on c.user_id = m.user_id));
end $$;
create or replace function public.admin_set_member(p_user uuid, p_status text) returns void language plpgsql security definer set search_path = '' as $$
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  if p_status not in ('active', 'removed', 'pending') then raise exception 'unknown status'; end if;
  update public.members set status = p_status where user_id = p_user and role <> 'owner';
end $$;
create or replace function public.admin_set_budget(p_budget integer) returns void language plpgsql security definer set search_path = '' as $$
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  update public.app_settings set daily_budget = p_budget; -- takes effect at the next reset
end $$;
create or replace function public.admin_set_ai(p_enabled boolean) returns void language plpgsql security definer set search_path = '' as $$
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  update public.app_settings set ai_enabled = p_enabled;
end $$;

alter table public.app_settings enable row level security;
alter table public.members enable row level security;
alter table public.sync_records enable row level security;
alter table public.daily_snapshots enable row level security;
alter table public.daily_allocations enable row level security;
alter table public.credit_accounts enable row level security;
alter table public.credit_ledger enable row level security;
alter table public.checkouts enable row level security;
alter table public.usage_ledger enable row level security;
alter table public.resource_packs enable row level security;

-- Nobody writes to tables directly. Everything goes through the checked functions above.
revoke all on public.app_settings, public.members, public.sync_records, public.daily_snapshots, public.daily_allocations, public.credit_accounts, public.credit_ledger, public.checkouts, public.usage_ledger, public.resource_packs from anon, authenticated;
grant select on public.members, public.sync_records, public.daily_allocations, public.credit_accounts, public.credit_ledger, public.checkouts, public.usage_ledger, public.resource_packs to authenticated;
grant all on public.app_settings, public.members, public.sync_records, public.daily_snapshots, public.daily_allocations, public.credit_accounts, public.credit_ledger, public.checkouts, public.usage_ledger, public.resource_packs to service_role;
grant usage on schema private to authenticated, service_role;

do $$ declare t text; begin
  foreach t in array array['members', 'daily_allocations', 'credit_accounts', 'credit_ledger', 'checkouts', 'usage_ledger'] loop
    execute format('drop policy if exists own_rows on public.%I', t);
    execute format('create policy own_rows on public.%I for select to authenticated using (user_id = (select auth.uid()))', t);
  end loop;
end $$;
drop policy if exists own_progress on public.sync_records;
create policy own_progress on public.sync_records for select to authenticated using (user_id = (select auth.uid()) and (select private.verified(auth.uid())));
drop policy if exists shared_packs on public.resource_packs;
create policy shared_packs on public.resource_packs for select to authenticated using (may_share and (select private.is_active(auth.uid())));

revoke execute on function public.push_records(jsonb), public.my_usage(), public.admin_group(), public.admin_set_member(uuid, text), public.admin_set_budget(integer), public.admin_set_ai(boolean), public.admin_add_credit(uuid, integer, text), public.reserve_request(uuid, text, text, boolean, timestamptz), public.settle_request(uuid, text, text, integer, integer, bigint, text), public.release_request(uuid, text), public.confirm_checkout(uuid, text, integer) from public, anon, authenticated;
revoke execute on all functions in schema private from public, anon, authenticated;
grant execute on function private.verified(uuid), private.is_active(uuid), private.is_admin(uuid) to authenticated, service_role;
grant execute on function public.push_records(jsonb), public.my_usage(), public.admin_group(), public.admin_set_member(uuid, text), public.admin_set_budget(integer), public.admin_set_ai(boolean), public.admin_add_credit(uuid, integer, text) to authenticated;
grant execute on function public.reserve_request(uuid, text, text, boolean, timestamptz), public.settle_request(uuid, text, text, integer, integer, bigint, text), public.release_request(uuid, text), public.confirm_checkout(uuid, text, integer) to service_role;

-- Private bucket for packs you have permission to share. Only .revpack files up to 200 MB.
insert into storage.buckets (id, name, public, file_size_limit) values ('packs', 'packs', false, 209715200) on conflict (id) do nothing;
drop policy if exists revise_read_packs on storage.objects;
create policy revise_read_packs on storage.objects for select to authenticated using (bucket_id = 'packs' and private.is_active(auth.uid()) and exists (select 1 from public.resource_packs p where p.path = name and p.may_share));

-- Takes the daily snapshot on time where pg_cron is available. Without it, the first request of the day does the same job.
do $$ begin
  create extension if not exists pg_cron;
  perform cron.schedule('revise-daily-allowance', '*/5 * * * *', 'select private.ensure_day()');
exception when others then raise notice 'pg_cron is not available, so the allowance is created on first use.'; end $$;

-- ===== 20261225000100_individual_accounts.sql =====
-- Individual accounts sharing Gemini's free daily limit equally. Nothing here can spend money, as long as
-- billing is off for the Google project. AI starts switched off, so that can be checked first.
-- Google counts its free limit per project and resets it at midnight Pacific time, so this does the same.
alter table public.app_settings add column if not exists daily_free_requests integer not null default 450 check (daily_free_requests between 0 and 100000); -- under Google's limit, which was about 500 a day in December 2026
alter table public.app_settings add column if not exists minute_free_requests integer not null default 12 check (minute_free_requests between 1 and 1000); -- under Google's limit of about 15 a minute
alter table public.app_settings alter column reset_zone set default 'America/Los_Angeles';
update public.app_settings set reset_zone = 'America/Los_Angeles', reset_time = '00:00', topups_enabled = false, monthly_limit_micropence = 0;
alter table public.daily_snapshots add column if not exists closed boolean not null default false; -- Google said its free limit was reached
update public.daily_snapshots set next_reset = ((day + 1) + time '00:00') at time zone 'America/Los_Angeles';

-- Everyone is active from the start. The first account is the owner.
alter table public.members add column if not exists last_active timestamptz not null default now();
alter table public.members alter column status set default 'active';
do $$ begin -- once the owner approves people, pasting the setup again must not let everyone in
  if not exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = 'app_settings' and column_name = 'approval_needed') then update public.members set status = 'active' where status = 'pending'; end if;
end $$;
create or replace function private.on_verified() returns trigger language plpgsql security definer set search_path = '' as $$
begin
  if new.email_confirmed_at is null then return new; end if;
  perform pg_advisory_xact_lock(7001);
  insert into public.members (user_id, role, status) values (new.id, case when exists (select 1 from public.members where role = 'owner') then 'member' else 'owner' end, 'active') on conflict (user_id) do nothing;
  return new;
end $$;

create or replace function private.ensure_day(p_now timestamptz default now()) returns date language plpgsql security definer set search_path = '' as $$
declare s public.app_settings; d date := private.day_of(p_now);
begin
  if exists (select 1 from public.daily_snapshots where day = d) then return d; end if;
  select * into s from public.app_settings;
  insert into public.daily_snapshots (day, budget, members, next_reset) values (d, s.daily_free_requests, 0, ((d + 1) + s.reset_time) at time zone s.reset_zone) on conflict (day) do nothing;
  return d;
end $$;

-- An equal share of the day's free requests between everyone who has used the app in the last seven days.
create or replace function private.fair_share(p_now timestamptz default now()) returns integer language sql stable security definer set search_path = '' as
$$ select case when s.daily_free_requests = 0 then 0 else greatest(1, s.daily_free_requests / greatest(1, (select count(*) from public.members m where m.status = 'active' and m.last_active > p_now - interval '7 days'))::integer) end from public.app_settings s $$;
create or replace function private.day_is_full(p_day date) returns boolean language sql stable security definer set search_path = '' as
$$ select coalesce((select closed from public.daily_snapshots where day = p_day), false) or coalesce((select sum(used + reserved) from public.daily_allocations where day = p_day), 0) >= (select daily_free_requests from public.app_settings) $$;

-- Server only. Takes one free request before the provider is called. p_use_credit is ignored: there is no paid use.
create or replace function public.reserve_request(p_user uuid, p_request text, p_operation text, p_use_credit boolean default false, p_now timestamptz default now()) returns jsonb language plpgsql security definer set search_path = '' as $$
declare s public.app_settings; d date; u public.usage_ledger; cached text; nr timestamptz; share integer;
begin
  select * into s from public.app_settings;
  if not private.is_active(p_user) then return jsonb_build_object('ok', false, 'code', 'not_member'); end if;
  if not s.ai_enabled then return jsonb_build_object('ok', false, 'code', 'provider_disabled'); end if;
  if s.ai_provider = 'gemini' and not s.allow_gemini then return jsonb_build_object('ok', false, 'code', 'gemini_disabled'); end if;
  d := private.ensure_day(p_now); select next_reset into nr from public.daily_snapshots where day = d;
  perform pg_advisory_xact_lock(7003); -- one at a time, so two people can't both take the last request
  update public.members set last_active = greatest(last_active, p_now) where user_id = p_user;
  select * into u from public.usage_ledger where user_id = p_user and request_id = p_request for update;
  if found then
    if u.status = 'settled' then select body into cached from private.ai_results where usage_id = u.id; return jsonb_build_object('ok', true, 'replay', true, 'text', cached, 'model', u.model, 'input_tokens', u.input_tokens, 'output_tokens', u.output_tokens); end if;
    if u.status = 'reserved' and u.created_at > p_now - interval '5 minutes' then return jsonb_build_object('ok', false, 'code', 'in_progress'); end if;
    if u.status = 'reserved' then perform public.release_request(p_user, p_request); end if;
  end if;
  if private.day_is_full(d) then return jsonb_build_object('ok', false, 'code', 'free_limit', 'next_reset', nr); end if;
  if (select count(*) from public.usage_ledger where user_id = p_user and created_at > p_now - interval '1 minute' and request_id <> p_request) >= s.requests_per_minute
    or (select count(*) from public.usage_ledger where created_at > p_now - interval '1 minute' and request_id <> p_request) >= s.minute_free_requests then return jsonb_build_object('ok', false, 'code', 'rate_limited'); end if;
  share := private.fair_share(p_now);
  insert into public.daily_allocations (day, user_id, units) values (d, p_user, share) on conflict (day, user_id) do update set units = greatest(excluded.units, daily_allocations.used + daily_allocations.reserved);
  update public.daily_allocations set reserved = reserved + 1 where day = d and user_id = p_user and used + reserved < units;
  if not found then return jsonb_build_object('ok', false, 'code', 'out_of_allowance', 'next_reset', nr); end if;
  insert into public.usage_ledger (user_id, request_id, day, operation, source, status, hold_micropence, created_at) values (p_user, p_request, d, p_operation, 'free', 'reserved', 0, p_now)
  on conflict (user_id, request_id) do update set day = excluded.day, source = 'free', status = 'reserved', hold_micropence = 0, created_at = excluded.created_at;
  return jsonb_build_object('ok', true, 'replay', false, 'source', 'free');
end $$;

-- Server only. Google refused a request because the free limit is used up, so nobody tries again until it resets.
create or replace function public.close_day(p_now timestamptz default now()) returns void language sql security definer set search_path = '' as
$$ update public.daily_snapshots set closed = true where day = private.ensure_day(p_now) $$;

create or replace function public.my_usage() returns jsonb language plpgsql security definer set search_path = '' as $$
declare me uuid := auth.uid(); d date; a public.daily_allocations; s public.app_settings; m public.members;
begin
  if me is null or not private.verified(me) then raise exception 'not verified' using errcode = '42501'; end if;
  update public.members set last_active = now() where user_id = me; d := private.ensure_day(); select * into s from public.app_settings; select * into m from public.members where user_id = me; select * into a from public.daily_allocations where day = d and user_id = me;
  return jsonb_build_object('used', coalesce(a.used + a.reserved, 0), 'limit', greatest(private.fair_share(), coalesce(a.used + a.reserved, 0)), 'next_reset', (select next_reset from public.daily_snapshots where day = d),
    'credit_micropence', coalesce((select balance_micropence - held_micropence from public.credit_accounts where user_id = me), 0),
    'closed', private.day_is_full(d), 'ai_enabled', s.ai_enabled and coalesce(m.status = 'active', false) and (s.ai_provider <> 'gemini' or s.allow_gemini), 'topups_enabled', s.topups_enabled, 'spent_micropence', coalesce((select -sum(amount_micropence) from public.credit_ledger where user_id = me and kind = 'usage'), 0), 'status', m.status, 'role', m.role,
    'lines', coalesce((select jsonb_agg(x) from (select created_at as at, operation, coalesce(model, '') as model, status, case when source = 'free' and status = 'settled' then units else 0 end as units, case when source = 'credit' then cost_micropence else 0 end as cost_micropence from public.usage_ledger where user_id = me order by created_at desc limit 40) x), '[]'::jsonb));
end $$;

revoke execute on function private.fair_share(timestamptz), private.day_is_full(date), public.close_day(timestamptz) from public, anon, authenticated;
grant execute on function public.close_day(timestamptz) to service_role;

-- ===== 20261226000100_owner_approval.sql =====
-- The owner approves people for free AI marking from the app's Admin page. Everything else, such as syncing, works without approval.
-- Accounts that already exist keep what they have. Only new ones wait.
alter table public.app_settings add column if not exists approval_needed boolean not null default true;

create or replace function private.on_verified() returns trigger language plpgsql security definer set search_path = '' as $$
declare first boolean;
begin
  if new.email_confirmed_at is null then return new; end if;
  perform pg_advisory_xact_lock(7001); first := not exists (select 1 from public.members where role = 'owner');
  insert into public.members (user_id, role, status) values (new.id, case when first then 'owner' else 'member' end, case when first or not (select approval_needed from public.app_settings) then 'active' else 'pending' end) on conflict (user_id) do nothing;
  return new;
end $$;

create or replace function public.admin_group() returns jsonb language plpgsql security definer set search_path = '' as $$
declare d date;
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  d := private.ensure_day();
  return jsonb_build_object('settings', (select to_jsonb(s) - 'id' - 'last_remainder_seq' from public.app_settings s),
    'used_today', coalesce((select sum(used + reserved) from public.daily_allocations where day = d), 0), 'share', private.fair_share(), 'closed', private.day_is_full(d),
    'members', (select coalesce(jsonb_agg(jsonb_build_object('user_id', m.user_id, 'email', u.email, 'role', m.role, 'status', m.status, 'joined_at', m.joined_at, 'last_active', m.last_active, 'used_today', coalesce(a.used + a.reserved, 0), 'credit_micropence', coalesce(c.balance_micropence - c.held_micropence, 0)) order by m.seq), '[]'::jsonb)
      from public.members m join auth.users u on u.id = m.user_id left join public.credit_accounts c on c.user_id = m.user_id left join public.daily_allocations a on a.user_id = m.user_id and a.day = d));
end $$;

create or replace function public.admin_set_approval(p_needed boolean) returns void language plpgsql security definer set search_path = '' as $$
begin
  if not private.is_admin(auth.uid()) then raise exception 'admins only' using errcode = '42501'; end if;
  update public.app_settings set approval_needed = p_needed;
end $$;

-- Someone waiting for approval has no requests to spend, so the app says 0 rather than a share they can't use.
create or replace function public.my_usage() returns jsonb language plpgsql security definer set search_path = '' as $$
declare me uuid := auth.uid(); d date; a public.daily_allocations; s public.app_settings; m public.members;
begin
  if me is null or not private.verified(me) then raise exception 'not verified' using errcode = '42501'; end if;
  update public.members set last_active = now() where user_id = me; d := private.ensure_day(); select * into s from public.app_settings; select * into m from public.members where user_id = me; select * into a from public.daily_allocations where day = d and user_id = me;
  return jsonb_build_object('used', coalesce(a.used + a.reserved, 0), 'limit', case when coalesce(m.status = 'active', false) then greatest(private.fair_share(), coalesce(a.used + a.reserved, 0)) else 0 end, 'next_reset', (select next_reset from public.daily_snapshots where day = d),
    'credit_micropence', coalesce((select balance_micropence - held_micropence from public.credit_accounts where user_id = me), 0),
    'closed', private.day_is_full(d), 'ai_enabled', s.ai_enabled and coalesce(m.status = 'active', false) and (s.ai_provider <> 'gemini' or s.allow_gemini), 'topups_enabled', s.topups_enabled, 'spent_micropence', coalesce((select -sum(amount_micropence) from public.credit_ledger where user_id = me and kind = 'usage'), 0), 'status', m.status, 'role', m.role,
    'waiting', case when private.is_admin(me) then (select count(*) from public.members where status = 'pending') else 0 end,
    'lines', coalesce((select jsonb_agg(x) from (select created_at as at, operation, coalesce(model, '') as model, status, case when source = 'free' and status = 'settled' then units else 0 end as units, case when source = 'credit' then cost_micropence else 0 end as cost_micropence from public.usage_ledger where user_id = me order by created_at desc limit 40) x), '[]'::jsonb));
end $$;

revoke execute on function public.admin_set_approval(boolean) from public, anon;
grant execute on function public.admin_set_approval(boolean) to authenticated;

commit;

select 'Setup finished. The first account you create in the app becomes the owner.' as result;
