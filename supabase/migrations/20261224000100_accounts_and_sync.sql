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
