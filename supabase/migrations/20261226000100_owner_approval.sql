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
