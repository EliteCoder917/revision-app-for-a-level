-- Pay as you go. Someone the owner hasn't approved gets no free requests, but can spend credit they have paid for.
-- Approved members keep their free share. Removed members can't use the AI at all.
create or replace function public.reserve_request(p_user uuid, p_request text, p_operation text, p_use_credit boolean default false, p_now timestamptz default now()) returns jsonb language plpgsql security definer set search_path = '' as $$
declare s public.app_settings; d date; u public.usage_ledger; src text; cached text; nr timestamptz; capped boolean; approved boolean;
begin
  select * into s from public.app_settings;
  if not private.verified(p_user) or not exists (select 1 from public.members where user_id = p_user) then return jsonb_build_object('ok', false, 'code', 'not_member'); end if;
  approved := private.is_active(p_user);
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
  if approved and not capped then update public.daily_allocations set reserved = reserved + 1 where day = d and user_id = p_user and used + reserved < units; end if;
  if approved and not capped and found then src := 'free';
  elsif p_use_credit then -- only this person's own balance is ever looked at or reduced
    update public.credit_accounts set held_micropence = held_micropence + s.hold_micropence where user_id = p_user and balance_micropence - held_micropence >= s.hold_micropence;
    if not found then return jsonb_build_object('ok', false, 'code', 'out_of_credit', 'next_reset', nr); end if;
    src := 'credit';
  else return jsonb_build_object('ok', false, 'code', case when not approved then 'payment_required' when capped then 'spending_limit' else 'out_of_allowance' end, 'next_reset', nr); end if;
  insert into public.usage_ledger (user_id, request_id, day, operation, source, status, hold_micropence, created_at) values (p_user, p_request, d, p_operation, src, 'reserved', case when src = 'credit' then s.hold_micropence else 0 end, p_now)
  on conflict (user_id, request_id) do update set day = excluded.day, source = excluded.source, status = 'reserved', hold_micropence = excluded.hold_micropence, created_at = excluded.created_at;
  return jsonb_build_object('ok', true, 'replay', false, 'source', src);
end $$;

create or replace function public.my_usage() returns jsonb language plpgsql security definer set search_path = '' as $$
declare me uuid := auth.uid(); d date; a public.daily_allocations; s public.app_settings; m public.members;
begin
  if me is null or not private.verified(me) then raise exception 'not verified' using errcode = '42501'; end if;
  d := private.ensure_day(); select * into s from public.app_settings; select * into m from public.members where user_id = me; select * into a from public.daily_allocations where day = d and user_id = me;
  return jsonb_build_object('used', coalesce(a.used + a.reserved, 0), 'limit', case when m.status = 'active' then coalesce(a.units, 0) else 0 end, 'next_reset', (select next_reset from public.daily_snapshots where day = d),
    'credit_micropence', coalesce((select balance_micropence - held_micropence from public.credit_accounts where user_id = me), 0),
    'ai_enabled', s.ai_enabled and m.status in ('active', 'pending') and (s.ai_provider <> 'gemini' or s.allow_gemini), 'topups_enabled', s.topups_enabled, 'spent_micropence', coalesce((select -sum(amount_micropence) from public.credit_ledger where user_id = me and kind = 'usage'), 0), 'status', m.status, 'role', m.role,
    'lines', coalesce((select jsonb_agg(x) from (select created_at as at, operation, coalesce(model, '') as model, status, case when source = 'free' and status = 'settled' then units else 0 end as units, case when source = 'credit' then cost_micropence else 0 end as cost_micropence from public.usage_ledger where user_id = me order by created_at desc limit 40) x), '[]'::jsonb));
end $$;
