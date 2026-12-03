-- =============================================================================
-- Vivid Pulse / Qutb v3.2.3 — Full Realtime Publication & Cloud Sync Watermark
-- Enables instant event-driven sync on ALL tables (zero idle polling waste)
-- =============================================================================

-- 1. Ensure ALL synced & portal tables broadcast Realtime postgres_changes
do $$
declare
  tbl text;
begin
  foreach tbl in array array[
    'clients',
    'team_members',
    'contracts',
    'task_items',
    'payment_records',
    'bank_checks',
    'company_expenses',
    'subscription_items',
    'lead_proposals',
    'client_brand_kits',
    'profiles',
    'advance_requests',
    'chat_rooms',
    'chat_messages',
    'agency_custom_extensions',
    'entity_custom_values',
    'zaid_memories',
    'zaid_chat_messages'
  ] loop
    begin
      execute format('alter publication supabase_realtime add table public.%I', tbl);
    exception when duplicate_object then
      null;
    end;
  end loop;
end $$;

-- 2. Admin-only ultra-fast watermark RPC (1 single query across all 13 synced tables)
-- Detects inserts, updates (max updated_at), and deletes (count) in < 5ms
-- so Desktop skips sync completely when nothing changed on either side.
create or replace function public.get_cloud_sync_watermark()
returns jsonb
language plpgsql
stable
security invoker
set search_path = ''
as $$
declare
  v_fp text;
begin
  if not private.is_admin() then
    raise exception 'Forbidden: Admin role required' using errcode = '42501';
  end if;

  select concat_ws('|',
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.clients),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.team_members),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.contracts),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.task_items),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.payment_records),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.bank_checks),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.company_expenses),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.subscription_items),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.lead_proposals),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.agency_custom_extensions),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.entity_custom_values),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.zaid_memories),
    (select count(*)::text || ':' || coalesce(extract(epoch from max(updated_at))::text, '0') from public.zaid_chat_messages)
  ) into v_fp;

  return jsonb_build_object('watermark', v_fp);
end;
$$;

revoke all on function public.get_cloud_sync_watermark() from public, anon;
grant execute on function public.get_cloud_sync_watermark() to authenticated;
