-- Individual accounts. There is no group: nobody needs approving, and each person has their own daily AI allowance.
-- monthly_limit_micropence caps what everyone's free requests can cost the app's owner in a month.
alter table public.app_settings add column if not exists daily_per_person integer not null default 50 check (daily_per_person between 0 and 10000);
alter table public.app_settings alter column monthly_limit_micropence set default 500000000, alter column ai_enabled set default true, alter column requests_per_minute set default 20;
update public.app_settings set ai_enabled = true, requests_per_minute = greatest(requests_per_minute, 20), monthly_limit_micropence = case when monthly_limit_micropence = 0 then 500000000 else monthly_limit_micropence end; -- £5
alter table public.members alter column status set default 'active';
update public.members set status = 'active' where status = 'pending';

-- The first account still becomes the owner, who can change settings. Everyone is active from the start.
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
  insert into public.daily_snapshots (day, budget, members, next_reset) values (d, s.daily_per_person, 0, ((d + 1) + s.reset_time) at time zone s.reset_zone) on conflict (day) do nothing;
  return d;
end $$;

-- Gives one person their own allowance for today, the first time they need it.
create or replace function private.ensure_person(p_user uuid, p_now timestamptz default now()) returns date language plpgsql security definer set search_path = '' as $$
declare d date := private.ensure_day(p_now);
begin
  if private.is_active(p_user) then insert into public.daily_allocations (day, user_id, units) select d, p_user, s.daily_per_person from public.app_settings s on conflict (day, user_id) do nothing; end if;
  return d;
end $$;

create or replace function public.reserve_request(p_user uuid, p_request text, p_operation text, p_use_credit boolean default false, p_now timestamptz default now()) returns jsonb language plpgsql security definer set search_path = '' as $$
declare s public.app_settings; d date; u public.usage_ledger; src text; cached text; nr timestamptz; capped boolean;
begin
  select * into s from public.app_settings;
  if not private.is_active(p_user) then return jsonb_build_object('ok', false, 'code', 'not_member'); end if;
  if not s.ai_enabled then return jsonb_build_object('ok', false, 'code', 'provider_disabled'); end if;
  if s.ai_provider = 'gemini' and not s.allow_gemini then return jsonb_build_object('ok', false, 'code', 'gemini_disabled'); end if;
  d := private.ensure_person(p_user, p_now); select next_reset into nr from public.daily_snapshots where day = d;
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

create or replace function public.my_usage() returns jsonb language plpgsql security definer set search_path = '' as $$
declare me uuid := auth.uid(); d date; a public.daily_allocations; s public.app_settings; m public.members;
begin
  if me is null or not private.verified(me) then raise exception 'not verified' using errcode = '42501'; end if;
  d := private.ensure_person(me); select * into s from public.app_settings; select * into m from public.members where user_id = me; select * into a from public.daily_allocations where day = d and user_id = me;
  return jsonb_build_object('used', coalesce(a.used + a.reserved, 0), 'limit', coalesce(a.units, 0), 'next_reset', (select next_reset from public.daily_snapshots where day = d),
    'credit_micropence', coalesce((select balance_micropence - held_micropence from public.credit_accounts where user_id = me), 0),
    'ai_enabled', s.ai_enabled and coalesce(m.status = 'active', false) and (s.ai_provider <> 'gemini' or s.allow_gemini), 'topups_enabled', s.topups_enabled, 'spent_micropence', coalesce((select -sum(amount_micropence) from public.credit_ledger where user_id = me and kind = 'usage'), 0), 'status', m.status, 'role', m.role,
    'lines', coalesce((select jsonb_agg(x) from (select created_at as at, operation, coalesce(model, '') as model, status, case when source = 'free' and status = 'settled' then units else 0 end as units, case when source = 'credit' then cost_micropence else 0 end as cost_micropence from public.usage_ledger where user_id = me order by created_at desc limit 40) x), '[]'::jsonb));
end $$;

revoke execute on function private.ensure_person(uuid, timestamptz) from public, anon, authenticated;
