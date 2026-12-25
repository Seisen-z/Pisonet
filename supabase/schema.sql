-- Pisonet backend. Safe to run on a new project or over the previous version
-- (sales history is kept). Run it all in the Supabase SQL Editor, then set the owner
-- password in Table Editor > shop_settings > owner_key. Edit that cell any time to change it.
--
-- Access model:
--   * No table is reachable through the API. Everything goes through the functions below.
--   * Owner: login_owner() exchanges the owner key for a 7-day session token (x-owner-token).
--   * PC:    enroll_pc() exchanges a one-time pairing code for that PC's own token (x-pc-token).
--            A PC token can only request time and read its own state. It can never approve time.

begin;

create schema if not exists extensions;
create extension if not exists pgcrypto with schema extensions;

-- ---------------------------------------------------------------- remove the old API
drop policy if exists pcs_shop_select on public.pcs;
drop policy if exists pcs_shop_insert on public.pcs;
drop policy if exists pcs_shop_update on public.pcs;
drop policy if exists daily_sales_shop_select on public.daily_sales;
drop policy if exists audit_logs_shop_select on public.audit_logs;
drop policy if exists audit_logs_shop_delete on public.audit_logs;

drop function if exists public.verify_owner_login(text);
drop function if exists public.get_shop_settings();
drop function if exists public.request_pc_time(text, integer, boolean);
drop function if exists public.owner_accept_request(text, text, date);
drop function if exists public.is_valid_shop_key(text);
drop function if exists public.request_shop_key();
drop function if exists public.check_rate_limit(text, integer, integer, integer);
drop function if exists public.update_shop_settings(text, text, integer, integer, integer);

-- ---------------------------------------------------------------- tables
create table if not exists public.shop_settings (
  id integer primary key default 1,
  currency_symbol text not null default '₱',
  currency_code text not null default 'PHP',
  minutes_per_peso integer not null default 4 check (minutes_per_peso between 1 and 60),
  min_minutes integer not null default 20 check (min_minutes between 1 and 240),
  step_minutes integer not null default 4 check (step_minutes between 1 and 60),
  updated_at timestamptz not null default now()
);

create table if not exists public.pcs (
  pc_name text primary key check (char_length(pc_name) between 1 and 32),
  shop_id text not null default '1',
  status text not null default 'LOCKED' check (status in ('LOCKED', 'PENDING', 'ACTIVE', 'GRACE', 'SHUTDOWN')),
  requested_minutes integer not null default 0 check (requested_minutes between 0 and 480),
  approved_minutes integer not null default 0 check (approved_minutes between 0 and 480),
  updated_at timestamptz not null default now()
);

create table if not exists public.daily_sales (
  shop_id text not null default '1',
  sale_date date not null default current_date,
  currency text not null default 'PHP',
  total_minutes integer not null default 0 check (total_minutes >= 0),
  total_amount numeric(10, 2) not null default 0 check (total_amount >= 0),
  sessions_count integer not null default 0 check (sessions_count >= 0),
  updated_at timestamptz not null default now(),
  primary key (shop_id, sale_date)
);

create table if not exists public.audit_logs (
  id bigint generated always as identity primary key,
  shop_id text not null default '1',
  pc_name text not null,
  action text not null,
  minutes integer not null default 0 check (minutes >= 0),
  amount numeric(10, 2) not null default 0 check (amount >= 0),
  currency text not null default 'PHP',
  created_at timestamptz not null default now()
);

create table if not exists public.rate_limits (
  bucket_key text primary key,
  hits integer not null default 0,
  window_start timestamptz not null default now(),
  blocked_until timestamptz
);

-- Upgrade: the old version stored the owner key in plain text on every row. Remove it everywhere.
do $$
declare
  t text;
begin
  if exists (select 1 from information_schema.columns
             where table_schema = 'public' and table_name = 'shop_settings' and column_name = 'secret_key') then
    foreach t in array array['pcs', 'daily_sales', 'audit_logs'] loop
      if exists (select 1 from information_schema.columns
                 where table_schema = 'public' and table_name = t and column_name = 'secret_key') then
        -- Rows saved under some other key were never visible to this shop; keep them, but apart.
        execute format(
          'update public.%I set secret_key = case
             when secret_key = (select s.secret_key from public.shop_settings s order by s.id limit 1) then ''1''
             else ''legacy-'' || left(encode(sha256(convert_to(secret_key, ''UTF8'')), ''hex''), 12) end', t);
        execute format('alter table public.%I rename column secret_key to shop_id', t);
        execute format('alter table public.%I alter column shop_id set default ''1''', t);
      end if;
    end loop;
    alter table public.shop_settings drop column secret_key;
  end if;
end;
$$;

alter table public.shop_settings add column if not exists owner_key text;
alter table public.shop_settings add column if not exists preset_minutes integer[] not null default '{20,40,60,80}';
alter table public.shop_settings drop column if exists owner_key_hash;
drop function if exists public.set_owner_key(text);
insert into public.shop_settings (id) values (1) on conflict (id) do nothing;

-- granted_total only ever goes up. The PC adds the difference since it last looked, so an
-- approval is never lost or counted twice when a network request fails.
alter table public.pcs add column if not exists token_hash text;
alter table public.pcs add column if not exists granted_total bigint not null default 0;
-- Sent by the PC on every poll, so the dashboard can show time left and spot PCs that are off
alter table public.pcs add column if not exists seconds_left integer;
alter table public.pcs add column if not exists last_seen_at timestamptz;
-- Paid time to give back if the PC restarts. Only an owner approval can raise it.
-- resume_granted is the granted_total the PC had already been told about.
alter table public.pcs add column if not exists resume_seconds integer not null default 0;
alter table public.pcs add column if not exists resume_granted bigint not null default 0;
create unique index if not exists idx_pcs_token_hash on public.pcs (token_hash);

drop index if exists public.idx_pcs_secret_key;
drop index if exists public.idx_audit_logs_secret_created;
create index if not exists idx_audit_logs_shop_created on public.audit_logs (shop_id, created_at desc);

create table if not exists public.owner_sessions (
  token_hash text primary key,
  created_at timestamptz not null default now(),
  expires_at timestamptz not null
);

create table if not exists public.pairing_codes (
  code_hash text primary key,
  expires_at timestamptz not null
);

-- ---------------------------------------------------------------- internal helpers
create or replace function public._header(p_name text)
returns text language sql stable set search_path = ''
as $$
  select nullif(nullif(current_setting('request.headers', true), '')::json ->> p_name, '');
$$;

create or replace function public._sha256(p_value text)
returns text language sql immutable set search_path = ''
as $$
  select encode(sha256(convert_to(p_value, 'UTF8')), 'hex');
$$;

-- cf-connecting-ip is set by Supabase's edge and cannot be chosen by the caller, unlike
-- x-forwarded-for. IPv6 is grouped by /64 because one connection owns that whole range.
create or replace function public._client_ip()
returns text language plpgsql stable set search_path = ''
as $$
declare
  v_ip inet;
begin
  v_ip := public._header('cf-connecting-ip')::inet;
  if v_ip is null then return 'unknown'; end if;
  if family(v_ip) = 6 then
    return network(set_masklen(v_ip, 64))::text;
  end if;
  return host(v_ip);
exception when others then
  return 'unknown';
end;
$$;

-- Counts one hit. Returns 0 when allowed, otherwise the seconds to wait.
create or replace function public._rate_limit(p_bucket text, p_max integer, p_window integer, p_block integer)
returns integer language plpgsql security definer set search_path = ''
as $$
declare
  v_now timestamptz := clock_timestamp();
  v_row public.rate_limits%rowtype;
begin
  if random() < 0.01 then
    delete from public.rate_limits
    where window_start < v_now - interval '1 day'
      and (blocked_until is null or blocked_until < v_now);
  end if;

  insert into public.rate_limits (bucket_key, hits, window_start)
  values (p_bucket, 0, v_now)
  on conflict (bucket_key) do nothing;

  select * into v_row from public.rate_limits where bucket_key = p_bucket for update;

  if v_row.blocked_until > v_now then
    return greatest(1, ceil(extract(epoch from v_row.blocked_until - v_now))::integer);
  end if;

  if v_row.blocked_until is not null or v_row.window_start + make_interval(secs => p_window) <= v_now then
    update public.rate_limits set hits = 1, window_start = v_now, blocked_until = null
    where bucket_key = p_bucket;
    return 0;
  end if;

  if v_row.hits >= p_max then
    update public.rate_limits set blocked_until = v_now + make_interval(secs => p_block)
    where bucket_key = p_bucket;
    return p_block;
  end if;

  update public.rate_limits set hits = hits + 1 where bucket_key = p_bucket;
  return 0;
end;
$$;

create or replace function public._enforce_limit(p_bucket text, p_max integer, p_window integer)
returns void language plpgsql security definer set search_path = ''
as $$
declare
  v_retry integer := public._rate_limit(p_bucket, p_max, p_window, p_window);
begin
  if v_retry > 0 then
    raise exception 'Too many requests. Please wait and try again.' using errcode = 'P0001';
  end if;
end;
$$;

create or replace function public._require_owner(p_bucket text, p_max integer, p_window integer)
returns void language plpgsql security definer set search_path = ''
as $$
declare
  v_hash text := public._sha256(public._header('x-owner-token'));
begin
  if v_hash is null or not exists (
    select 1 from public.owner_sessions s where s.token_hash = v_hash and s.expires_at > now()
  ) then
    raise exception 'Session expired. Please log in again.' using errcode = '42501';
  end if;
  perform public._enforce_limit('owner:' || p_bucket || ':' || left(v_hash, 16), p_max, p_window);
end;
$$;

create or replace function public._require_pc(p_bucket text, p_max integer, p_window integer)
returns text language plpgsql security definer set search_path = ''
as $$
declare
  v_name text;
begin
  select p.pc_name into v_name
  from public.pcs p
  where p.token_hash = public._sha256(public._header('x-pc-token'));

  if v_name is null then
    raise exception 'This PC is not paired.' using errcode = '42501';
  end if;
  perform public._enforce_limit('pc:' || p_bucket || ':' || v_name, p_max, p_window);
  return v_name;
end;
$$;

-- Editing owner_key in the Table Editor signs out every device that used the old password.
create or replace function public._owner_key_changed()
returns trigger language plpgsql security definer set search_path = ''
as $$
begin
  delete from public.owner_sessions;
  return new;
end;
$$;

drop trigger if exists owner_key_changed on public.shop_settings;
create trigger owner_key_changed after update on public.shop_settings
  for each row when (old.owner_key is distinct from new.owner_key)
  execute function public._owner_key_changed();

-- ---------------------------------------------------------------- owner API
-- 5 attempts per 15 minutes per network, then a 15 minute lock. Per network, so a stranger
-- cannot lock the owner out.
create or replace function public.login_owner(p_key text)
returns jsonb language plpgsql security definer set search_path = ''
as $$
declare
  v_bucket text := 'login:' || public._client_ip();
  v_retry integer;
  v_key text;
  v_token text;
begin
  v_retry := public._rate_limit(v_bucket, 5, 900, 900);
  if v_retry > 0 then
    return jsonb_build_object('ok', false, 'retry_after', v_retry, 'error', 'Too many attempts. Please wait.');
  end if;

  -- Spaces around the password are ignored. An empty cell means nobody can log in.
  select nullif(trim(s.owner_key), '') into v_key from public.shop_settings s where s.id = 1;
  if v_key is null or p_key is null or public._sha256(trim(p_key)) <> public._sha256(v_key) then
    return jsonb_build_object('ok', false, 'retry_after', 0, 'error', 'Incorrect owner key.');
  end if;

  delete from public.rate_limits where bucket_key = v_bucket;
  delete from public.owner_sessions where expires_at < now();
  v_token := encode(extensions.gen_random_bytes(32), 'hex');
  insert into public.owner_sessions (token_hash, expires_at)
  values (public._sha256(v_token), now() + interval '7 days');
  return jsonb_build_object('ok', true, 'token', v_token);
end;
$$;

create or replace function public.logout_owner()
returns void language sql security definer set search_path = ''
as $$
  delete from public.owner_sessions where token_hash = public._sha256(public._header('x-owner-token'));
$$;

create or replace function public.owner_dashboard()
returns jsonb language plpgsql security definer set search_path = ''
as $$
begin
  perform public._require_owner('read', 120, 60);
  return jsonb_build_object(
    'pcs', (select coalesce(jsonb_agg(jsonb_build_object(
        'pc_name', p.pc_name, 'status', p.status, 'requested_minutes', p.requested_minutes,
        'paired', p.token_hash is not null,
        'online', coalesce(p.last_seen_at > now() - interval '15 seconds', false),
        'last_seen_at', p.last_seen_at,
        'seconds_left', greatest(0, p.seconds_left - floor(extract(epoch from now() - p.last_seen_at))::integer), 'updated_at', p.updated_at) order by p.pc_name), '[]'::jsonb)
      from public.pcs p where p.shop_id = '1'),
    'daily_sales', (select coalesce(jsonb_agg(to_jsonb(d) - 'shop_id' order by d.sale_date desc), '[]'::jsonb)
      from (select * from public.daily_sales where shop_id = '1' order by sale_date desc limit 60) d),
    'audit_logs', (select coalesce(jsonb_agg(to_jsonb(a) - 'shop_id' order by a.created_at desc), '[]'::jsonb)
      from (select * from public.audit_logs where shop_id = '1' order by created_at desc limit 100) a),
    'settings', (select to_jsonb(s) - 'owner_key' - 'id' from public.shop_settings s where s.id = 1)
  );
end;
$$;

-- Adds paid time to a PC and records the sale. Only called by the owner functions below.
create or replace function public._grant_time(p_pc_name text, p_action text, p_minutes integer, p_sale_date date)
returns numeric language plpgsql security definer set search_path = ''
as $$
declare
  v_set public.shop_settings%rowtype;
  v_amount numeric(10, 2);
  v_date date := coalesce(p_sale_date, current_date);
begin
  if abs(v_date - current_date) > 1 then
    raise exception 'Invalid sale date.' using errcode = '22023';
  end if;

  select * into v_set from public.shop_settings where id = 1;
  v_amount := round(p_minutes::numeric / v_set.minutes_per_peso, 2);

  update public.pcs
  set status = 'ACTIVE', granted_total = granted_total + p_minutes,
      resume_seconds = resume_seconds + p_minutes * 60, updated_at = now()
  where pc_name = p_pc_name;

  insert into public.audit_logs (pc_name, action, minutes, amount, currency)
  values (p_pc_name, p_action, p_minutes, v_amount, v_set.currency_code);

  insert into public.daily_sales as d (sale_date, currency, total_minutes, total_amount, sessions_count)
  values (v_date, v_set.currency_code, p_minutes, v_amount, 1)
  on conflict (shop_id, sale_date) do update set
    currency = excluded.currency,
    total_minutes = d.total_minutes + excluded.total_minutes,
    total_amount = d.total_amount + excluded.total_amount,
    sessions_count = d.sessions_count + 1,
    updated_at = now();

  delete from public.audit_logs where created_at < now() - interval '7 days';
  return v_amount;
end;
$$;

-- p_expected_minutes is what the owner saw on screen. If the customer changed the request in the
-- meantime, nothing is approved, so nobody can pay for 20 minutes and receive 480.
create or replace function public.owner_accept_request(p_pc_name text, p_expected_minutes integer, p_sale_date date)
returns jsonb language plpgsql security definer set search_path = ''
as $$
declare
  v_pc public.pcs%rowtype;
  v_amount numeric(10, 2);
begin
  perform public._require_owner('write', 60, 60);

  select * into v_pc from public.pcs where pc_name = p_pc_name and shop_id = '1' for update;
  if not found or v_pc.requested_minutes <= 0 then
    return jsonb_build_object('ok', false, 'error', 'No pending request on this PC.');
  end if;
  if v_pc.requested_minutes is distinct from p_expected_minutes then
    return jsonb_build_object('ok', false, 'error',
      format('The request changed to %s mins. Check the new amount before accepting.', v_pc.requested_minutes));
  end if;

  update public.pcs set requested_minutes = 0 where pc_name = p_pc_name;
  v_amount := public._grant_time(p_pc_name, case when v_pc.status = 'ACTIVE' then 'PC_ADD' else 'ACCEPT' end,
                                 v_pc.requested_minutes, p_sale_date);
  return jsonb_build_object('ok', true, 'minutes', v_pc.requested_minutes, 'amount', v_amount);
end;
$$;

-- The customer pays at the counter and the owner adds time without a request from the PC.
create or replace function public.owner_extend_time(p_pc_name text, p_minutes integer, p_sale_date date)
returns jsonb language plpgsql security definer set search_path = ''
as $$
declare
  v_pc public.pcs%rowtype;
  v_amount numeric(10, 2);
begin
  perform public._require_owner('write', 60, 60);
  if p_minutes is null or p_minutes not between 1 and 480 then
    return jsonb_build_object('ok', false, 'error', 'Enter 1 to 480 minutes.');
  end if;

  select * into v_pc from public.pcs where pc_name = p_pc_name and shop_id = '1' for update;
  if not found or v_pc.status not in ('ACTIVE', 'GRACE') then
    return jsonb_build_object('ok', false, 'error', 'This PC is not in use, so there is no time to extend.');
  end if;
  if v_pc.last_seen_at is null or v_pc.last_seen_at < now() - interval '15 seconds' then
    return jsonb_build_object('ok', false, 'error', 'This PC is offline. Try again when it is back.');
  end if;

  v_amount := public._grant_time(p_pc_name, 'EXTEND', p_minutes, p_sale_date);
  return jsonb_build_object('ok', true, 'minutes', p_minutes, 'amount', v_amount);
end;
$$;

create or replace function public.owner_pc_action(p_pc_name text, p_action text)
returns void language plpgsql security definer set search_path = ''
as $$
begin
  perform public._require_owner('write', 60, 60);

  if p_action = 'REMOVE' then
    delete from public.pcs where pc_name = p_pc_name and shop_id = '1';
  elsif p_action in ('DECLINE', 'LOCK', 'SHUTDOWN') then
    update public.pcs
    set status = case
          when p_action = 'SHUTDOWN' then 'SHUTDOWN'
          when p_action = 'DECLINE' and status = 'ACTIVE' then 'ACTIVE'
          else 'LOCKED' end,
        resume_seconds = case when p_action = 'DECLINE' and status = 'ACTIVE' then resume_seconds else 0 end,
        requested_minutes = 0,
        updated_at = now()
    where pc_name = p_pc_name and shop_id = '1';
  else
    raise exception 'Unknown action.' using errcode = '22023';
  end if;
end;
$$;

create or replace function public.owner_clear_audit_logs()
returns void language plpgsql security definer set search_path = ''
as $$
begin
  perform public._require_owner('write', 60, 60);
  delete from public.audit_logs where shop_id = '1';
end;
$$;

create or replace function public.update_shop_settings(
  p_currency_symbol text, p_currency_code text,
  p_minutes_per_peso integer, p_min_minutes integer, p_step_minutes integer,
  p_preset_minutes integer[])
returns void language plpgsql security definer set search_path = ''
as $$
declare
  v_presets integer[];
begin
  perform public._require_owner('settings', 15, 60);

  -- Keep whole numbers 1..480, unique and sorted, at most 10; fall back to defaults if empty
  select array_agg(m order by m) into v_presets
  from (select distinct m from unnest(coalesce(p_preset_minutes, '{}'::integer[])) m where m between 1 and 480) q;
  if v_presets is null then v_presets := '{20,40,60,80}'; end if;
  if array_length(v_presets, 1) > 10 then v_presets := v_presets[1:10]; end if;

  update public.shop_settings
  set preset_minutes = v_presets,
      currency_symbol = left(coalesce(nullif(trim(p_currency_symbol), ''), '₱'), 4),
      currency_code = upper(left(coalesce(nullif(trim(p_currency_code), ''), 'PHP'), 6)),
      minutes_per_peso = p_minutes_per_peso,
      min_minutes = p_min_minutes,
      step_minutes = p_step_minutes,
      updated_at = now()
  where id = 1;
end;
$$;

-- One-time code, valid for 10 minutes, typed into a PC during setup.
create or replace function public.owner_create_pairing_code()
returns text language plpgsql security definer set search_path = ''
as $$
declare
  c_alphabet constant text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
  v_bytes bytea := extensions.gen_random_bytes(8);
  v_code text := '';
begin
  perform public._require_owner('pair', 20, 600);
  for i in 0..7 loop
    v_code := v_code || substr(c_alphabet, (get_byte(v_bytes, i) & 31) + 1, 1);
  end loop;
  delete from public.pairing_codes where expires_at < now();
  insert into public.pairing_codes (code_hash, expires_at)
  values (public._sha256(v_code), now() + interval '10 minutes');
  return v_code;
end;
$$;

-- ---------------------------------------------------------------- PC API
create or replace function public.enroll_pc(p_code text, p_pc_name text)
returns jsonb language plpgsql security definer set search_path = ''
as $$
declare
  v_name text := trim(coalesce(p_pc_name, ''));
  v_token text;
begin
  if public._rate_limit('enroll:' || public._client_ip(), 10, 600, 600) > 0 then
    return jsonb_build_object('ok', false, 'error', 'Too many attempts. Wait 10 minutes.');
  end if;
  if char_length(v_name) not between 1 and 32 then
    return jsonb_build_object('ok', false, 'error', 'PC name must be 1 to 32 characters.');
  end if;

  delete from public.pairing_codes
  where code_hash = public._sha256(upper(trim(coalesce(p_code, '')))) and expires_at > now();
  if not found then
    return jsonb_build_object('ok', false, 'error', 'Pairing code is wrong or expired.');
  end if;

  v_token := encode(extensions.gen_random_bytes(32), 'hex');
  insert into public.pcs (pc_name, token_hash) values (v_name, public._sha256(v_token))
  on conflict (pc_name) do update set
    shop_id = '1', token_hash = excluded.token_hash, status = 'LOCKED',
    resume_seconds = 0, requested_minutes = 0, updated_at = now();
  return jsonb_build_object('ok', true, 'token', v_token);
end;
$$;

-- p_seconds_left never adds time: it is shown in the dashboard and can only lower resume_seconds.
-- The PC sends null on its first poll after starting. If it was in use less than 10 minutes ago
-- (a crash or restart), the reply says how much paid time to give back.
drop function if exists public.pc_poll();
create or replace function public.pc_poll(p_seconds_left integer default null)
returns jsonb language plpgsql security definer set search_path = ''
as $$
declare
  v_name text := public._require_pc('poll', 60, 60);
begin
  if p_seconds_left is null then
    update public.pcs
    set resume_seconds = case when status = 'ACTIVE' and last_seen_at > now() - interval '10 minutes'
                              then resume_seconds else 0 end,
        resume_granted = granted_total, last_seen_at = now()
    where pc_name = v_name;
  else
    -- Time approved since the last poll is not in p_seconds_left yet, so it is added here
    update public.pcs
    set seconds_left = least(greatest(p_seconds_left, 0), 604800),
        resume_seconds = least(resume_seconds::bigint,
          least(greatest(p_seconds_left, 0), 604800) + (granted_total - resume_granted) * 60)::integer,
        resume_granted = granted_total, last_seen_at = now()
    where pc_name = v_name;
  end if;
  return (
    select jsonb_build_object(
      'status', p.status, 'granted_total', p.granted_total, 'resume_seconds', p.resume_seconds,
      'currency_symbol', s.currency_symbol, 'minutes_per_peso', s.minutes_per_peso,
      'min_minutes', s.min_minutes, 'step_minutes', s.step_minutes,
      'preset_minutes', s.preset_minutes)
    from public.pcs p cross join public.shop_settings s
    where p.pc_name = v_name and s.id = 1);
end;
$$;

-- The PC reports its own screen state. This grants no time and records no sale.
create or replace function public.pc_report(p_status text)
returns void language plpgsql security definer set search_path = ''
as $$
declare
  v_name text := public._require_pc('report', 20, 60);
begin
  if p_status is null or p_status not in ('LOCKED', 'GRACE', 'ACTIVE') then
    raise exception 'Invalid status.' using errcode = '22023';
  end if;
  -- Time was added in the last moment and the PC has not heard yet: it unlocks on its next poll
  if p_status = 'GRACE' and exists (
    select 1 from public.pcs where pc_name = v_name and status = 'ACTIVE' and granted_total > resume_granted) then
    return;
  end if;
  update public.pcs
  set status = p_status,
      resume_seconds = case when p_status = 'ACTIVE' then resume_seconds else 0 end,
      requested_minutes = case when p_status = 'GRACE' then requested_minutes else 0 end,
      updated_at = now()
  where pc_name = v_name;
  if p_status = 'ACTIVE' then
    insert into public.audit_logs (pc_name, action) values (v_name, 'PIN_UNLOCK');
  end if;
end;
$$;

create or replace function public.request_pc_time(p_minutes integer)
returns void language plpgsql security definer set search_path = ''
as $$
declare
  v_name text := public._require_pc('request', 6, 60);
  v_min integer;
begin
  if p_minutes is null or p_minutes not between 1 and 480 then
    raise exception 'Requested minutes out of range.' using errcode = '22023';
  end if;
  select min_minutes into v_min from public.shop_settings where id = 1;
  update public.pcs
  set requested_minutes = case when status = 'ACTIVE' then p_minutes else greatest(p_minutes, v_min) end,
      status = case when status = 'ACTIVE' then 'ACTIVE' else 'PENDING' end,
      updated_at = now()
  where pc_name = v_name;
end;
$$;

-- ---------------------------------------------------------------- lock everything down
-- Supabase grants new tables and functions to anon by default, so revoke from the roles by name.
do $$
declare
  t text;
  f regprocedure;
begin
  foreach t in array array['shop_settings', 'pcs', 'daily_sales', 'audit_logs',
                           'rate_limits', 'owner_sessions', 'pairing_codes'] loop
    execute format('alter table public.%I enable row level security', t);
    execute format('alter table public.%I force row level security', t);
    execute format('revoke all on table public.%I from public, anon, authenticated', t);
  end loop;

  for f in
    select p.oid::regprocedure from pg_proc p
    where p.pronamespace = 'public'::regnamespace
      and p.proname in ('_header', '_sha256', '_client_ip', '_rate_limit', '_enforce_limit',
                        '_require_owner', '_require_pc', '_owner_key_changed', '_grant_time')
  loop
    execute format('revoke all on function %s from public, anon, authenticated', f);
  end loop;

  for f in
    select p.oid::regprocedure from pg_proc p
    where p.pronamespace = 'public'::regnamespace
      and p.proname in ('login_owner', 'logout_owner', 'owner_dashboard', 'owner_accept_request', 'owner_extend_time',
                        'owner_pc_action', 'owner_clear_audit_logs', 'update_shop_settings',
                        'owner_create_pairing_code', 'enroll_pc', 'pc_poll', 'pc_report', 'request_pc_time')
  loop
    execute format('revoke all on function %s from public', f);
    execute format('grant execute on function %s to anon, authenticated', f);
  end loop;
end;
$$;

notify pgrst, 'reload schema';

commit;
