-- =============================================================================
-- Vivid Pulse / Qutb v3.2.0 — Unified Admin-Only Zaid AI Memories & Chat Threads
-- Strict Admin-only RLS + Realtime sync between Desktop SQLite and Mobile PWA
-- =============================================================================

-- 1. Unified Zaid Permanent Memory Table (mirrors SQLite ZaidMemoryItems)
create table if not exists public.zaid_memories (
  id uuid primary key default gen_random_uuid(),
  category text not null default 'preference'
    check (category in ('preference', 'client_note', 'workflow', 'fact', 'correction')),
  key text not null,
  content text not null,
  importance int not null default 3 check (importance between 1 and 5),
  usage_count int not null default 1 check (usage_count >= 1),
  created_at timestamptz not null default now(),
  last_used_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create unique index if not exists ux_zaid_memories_lower_key
  on public.zaid_memories (lower(key));

-- 2. Unified Zaid Chat Threads & Messages Table (mirrors SQLite ZaidChatMessages)
create table if not exists public.zaid_chat_messages (
  id uuid primary key default gen_random_uuid(),
  thread_id uuid not null default '00000000-0000-0000-0000-000000000000'::uuid,
  thread_title text not null default '',
  is_pinned boolean not null default false,
  role text not null check (role in ('user', 'assistant')),
  ack_phrase text not null default '',
  content text not null default '',
  provider_used text not null default '',
  model_used text not null default '',
  image_previews_json text not null default '[]',
  action_logs_json text not null default '[]',
  pending_confirmations_json text not null default '[]',
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create index if not exists ix_zaid_chat_messages_thread_created
  on public.zaid_chat_messages (thread_id, created_at);

create index if not exists ix_zaid_chat_messages_created_desc
  on public.zaid_chat_messages (created_at desc);

-- 3. Automatic updated_at triggers (uses existing private.touch_updated_at())
drop trigger if exists trg_zaid_memories_touch_updated_at on public.zaid_memories;
create trigger trg_zaid_memories_touch_updated_at
  before update on public.zaid_memories
  for each row execute function private.touch_updated_at();

drop trigger if exists trg_zaid_chat_messages_touch_updated_at on public.zaid_chat_messages;
create trigger trg_zaid_chat_messages_touch_updated_at
  before update on public.zaid_chat_messages
  for each row execute function private.touch_updated_at();

-- 4. Strict Admin-Only Row Level Security
alter table public.zaid_memories enable row level security;
alter table public.zaid_chat_messages enable row level security;

revoke all on table public.zaid_memories from anon;
revoke all on table public.zaid_chat_messages from anon;

drop policy if exists "zaid_memories_admin_all" on public.zaid_memories;
create policy "zaid_memories_admin_all"
  on public.zaid_memories
  for all
  to authenticated
  using ((select private.is_admin()))
  with check ((select private.is_admin()));

drop policy if exists "zaid_chat_messages_admin_all" on public.zaid_chat_messages;
create policy "zaid_chat_messages_admin_all"
  on public.zaid_chat_messages
  for all
  to authenticated
  using ((select private.is_admin()))
  with check ((select private.is_admin()));

-- 5. Enable Realtime replication safely (idempotent)
do $$
begin
  alter publication supabase_realtime add table public.zaid_memories;
exception when duplicate_object then null;
end $$;

do $$
begin
  alter publication supabase_realtime add table public.zaid_chat_messages;
exception when duplicate_object then null;
end $$;

do $$
begin
  alter publication supabase_realtime add table public.agency_custom_extensions;
exception when duplicate_object then null;
end $$;

do $$
begin
  alter publication supabase_realtime add table public.entity_custom_values;
exception when duplicate_object then null;
end $$;
