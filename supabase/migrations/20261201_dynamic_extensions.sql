-- Vivid Pulse / Makeen Agency OS v3 — Level A Dynamic Extensions Cloud Sync Migration
-- Idempotent & Backward Compatible (Safe to run multiple times on Supabase Postgres)

-- 1. Optional custom role columns on team_members and contract_items
alter table if exists public.team_members
  add column if not exists custom_role_key text not null default '',
  add column if not exists custom_role_title text not null default '';

alter table if exists public.contract_items
  add column if not exists custom_role_key text not null default '',
  add column if not exists custom_role_title text not null default '';

-- 2. Dynamic extensions table (CustomRole, CustomField, DashboardWidget, CustomView, UiOverride, ThemePreset)
create table if not exists public.agency_custom_extensions (
  id uuid primary key,
  extension_type text not null,
  key text not null,
  display_title text not null default '',
  payload_json text not null default '{}',
  is_enabled boolean not null default true,
  updated_at timestamptz not null default now()
);

create unique index if not exists ix_agency_custom_extensions_type_key
  on public.agency_custom_extensions (extension_type, key);

-- 3. Dynamic custom field values per entity (client, contract, task, team_member, check)
create table if not exists public.entity_custom_values (
  id uuid primary key,
  entity_type text not null,
  entity_id uuid not null,
  field_key text not null,
  field_value text not null default '',
  updated_at timestamptz not null default now()
);

create unique index if not exists ix_entity_custom_values_entity_field
  on public.entity_custom_values (entity_type, entity_id, field_key);

-- 4. Row Level Security (strict Admin write, safe authenticated read for non-sensitive UI metadata)
alter table public.agency_custom_extensions enable row level security;
alter table public.entity_custom_values enable row level security;

drop policy if exists "admin_full_agency_custom_extensions" on public.agency_custom_extensions;
create policy "admin_full_agency_custom_extensions"
  on public.agency_custom_extensions
  for all
  to authenticated
  using (exists (select 1 from public.profiles p where p.id = auth.uid() and p.role = 'admin' and p.is_active = true))
  with check (exists (select 1 from public.profiles p where p.id = auth.uid() and p.role = 'admin' and p.is_active = true));

drop policy if exists "team_read_safe_extensions" on public.agency_custom_extensions;
create policy "team_read_safe_extensions"
  on public.agency_custom_extensions
  for select
  to authenticated
  using (
    extension_type in ('CustomRole', 'CustomField', 'ClientField', 'MemberRoleMap', 'UiOverride', 'ThemePreset')
    and exists (select 1 from public.profiles p where p.id = auth.uid() and p.is_active = true)
  );

drop policy if exists "admin_full_entity_custom_values" on public.entity_custom_values;
create policy "admin_full_entity_custom_values"
  on public.entity_custom_values
  for all
  to authenticated
  using (exists (select 1 from public.profiles p where p.id = auth.uid() and p.role = 'admin' and p.is_active = true))
  with check (exists (select 1 from public.profiles p where p.id = auth.uid() and p.role = 'admin' and p.is_active = true));
