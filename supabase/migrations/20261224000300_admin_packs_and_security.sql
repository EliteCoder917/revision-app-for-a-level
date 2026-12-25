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
