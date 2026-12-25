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
