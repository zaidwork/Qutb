-- =============================================================================
-- Vivid Pulse / Qutb v3.2.4 — Automatic updated_at Triggers on All Synced Tables
-- Ensures every UPDATE automatically bumps updated_at for instant watermark & pull sync
-- =============================================================================

do $$
declare
  tbl text;
  trg text;
begin
  foreach tbl in array array[
    'clients',
    'team_members',
    'contracts',
    'task_items',
    'payment_records',
    'bank_checks',
    'lead_proposals',
    'agency_custom_extensions',
    'entity_custom_values'
  ] loop
    trg := 'trg_' || tbl || '_touch_updated_at';
    execute format('drop trigger if exists %I on public.%I', trg, tbl);
    execute format(
      'create trigger %I before update on public.%I for each row execute function private.touch_updated_at()',
      trg, tbl
    );
  end loop;
end $$;
