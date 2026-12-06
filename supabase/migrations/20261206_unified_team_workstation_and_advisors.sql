-- =============================================================================
-- Vivid Pulse / Qutb v3.3.0 — Unified Multi-Device Team Workstation & Security Hardening
-- 1. Allow team_member deliverable uploads for both contract-linked AND standalone tasks
-- 2. Harden public.rls_auto_enable() EXECUTE privileges (resolves Supabase Security Advisor warning)
-- =============================================================================

-- 1. Helper predicate: can current team_member access a task_id directly?
CREATE OR REPLACE FUNCTION private.can_access_deliverable_scope(p_scope_id uuid)
RETURNS boolean
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
  SELECT
    private.is_admin()
    OR private.can_read_contract(p_scope_id)
    OR (
      private.current_profile_role() = 'team_member'
      AND EXISTS (
        SELECT 1
        FROM public.task_items t
        WHERE t.id = p_scope_id
          AND t.assigned_to_user_id = private.current_linked_entity_id()
      )
    );
$$;

REVOKE ALL ON FUNCTION private.can_access_deliverable_scope(uuid) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION private.can_access_deliverable_scope(uuid) TO authenticated;

-- 2. Upgrade storage.objects policies so standalone task deliverables work seamlessly
DROP POLICY IF EXISTS portal_files_insert ON storage.objects;
CREATE POLICY portal_files_insert ON storage.objects
FOR INSERT TO authenticated
WITH CHECK (
  bucket_id = 'portal-files'
  AND strpos(name, '..') = 0
  AND (
    (SELECT private.is_admin())
    OR (
      (storage.foldername(name))[1] = 'chat'
      AND private.try_parse_uuid((storage.foldername(name))[2]) IS NOT NULL
      AND private.is_room_member(private.try_parse_uuid((storage.foldername(name))[2]))
    )
    OR (
      (storage.foldername(name))[1] = 'deliverables'
      AND (SELECT private.current_profile_role()) = 'team_member'
      AND private.try_parse_uuid((storage.foldername(name))[2]) IS NOT NULL
      AND private.can_access_deliverable_scope(private.try_parse_uuid((storage.foldername(name))[2]))
    )
  )
);

DROP POLICY IF EXISTS portal_files_select ON storage.objects;
CREATE POLICY portal_files_select ON storage.objects
FOR SELECT TO authenticated
USING (
  bucket_id = 'portal-files'
  AND strpos(name, '..') = 0
  AND (
    (SELECT private.is_admin())
    OR (
      (storage.foldername(name))[1] = 'chat'
      AND private.try_parse_uuid((storage.foldername(name))[2]) IS NOT NULL
      AND private.is_room_member(private.try_parse_uuid((storage.foldername(name))[2]))
    )
    OR (
      (storage.foldername(name))[1] = 'deliverables'
      AND private.try_parse_uuid((storage.foldername(name))[2]) IS NOT NULL
      AND private.can_access_deliverable_scope(private.try_parse_uuid((storage.foldername(name))[2]))
    )
  )
);

-- 3. Harden rls_auto_enable() (event trigger helper should never be executable by anon/authenticated)
DO $$
BEGIN
  IF EXISTS (
    SELECT 1 FROM pg_proc p
    JOIN pg_namespace n ON n.oid = p.pronamespace
    WHERE n.nspname = 'public' AND p.proname = 'rls_auto_enable'
  ) THEN
    REVOKE ALL ON FUNCTION public.rls_auto_enable() FROM PUBLIC, anon, authenticated;
  END IF;
END $$;

-- 4. Upgrade toggle_task_stopwatch_atomic:
--    - Auto-stops & saves any other running task for the SAME assignee (prevents overlapping timers)
--    - Uses 4-decimal precision (sub-second accuracy) on server UTC clock
CREATE OR REPLACE FUNCTION public.toggle_task_stopwatch_atomic(p_task_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
SET search_path TO ''
AS $function$
DECLARE
  v_role text;
  v_linked uuid;
  v_task public.task_items%rowtype;
  v_now timestamptz := now();
  v_elapsed_hours numeric(12,4);
BEGIN
  v_role := (SELECT private.current_profile_role());
  v_linked := (SELECT private.current_linked_entity_id());

  IF v_role IS NULL OR v_role NOT IN ('admin', 'team_member') THEN
    RAISE EXCEPTION 'Unauthorized';
  END IF;

  SELECT * INTO v_task FROM public.task_items WHERE id = p_task_id FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'المهمة غير موجودة.');
  END IF;
  IF v_role <> 'admin' AND v_task.assigned_to_user_id IS DISTINCT FROM v_linked THEN
    RAISE EXCEPTION 'Forbidden';
  END IF;

  IF NOT COALESCE(v_task.is_timer_running, false) THEN
    -- إيقاف وحفظ أي عداد آخر جارٍ لنفس عضو الفريق تلقائياً لمنع تداخل الساعات
    UPDATE public.task_items
    SET actual_hours_spent = ROUND(
          COALESCE(actual_hours_spent, 0) +
          GREATEST(0, LEAST(12, ROUND(EXTRACT(EPOCH FROM (v_now - COALESCE(timer_started_at, v_now))) / 3600.0, 4))),
          4
        ),
        is_timer_running = false,
        timer_started_at = NULL,
        updated_at = v_now
    WHERE assigned_to_user_id = v_task.assigned_to_user_id
      AND id <> p_task_id
      AND COALESCE(is_timer_running, false) = true;

    UPDATE public.task_items
    SET is_timer_running = true,
        timer_started_at = v_now,
        status = CASE WHEN status = 1 THEN 2 ELSE status END,
        updated_at = v_now
    WHERE id = p_task_id;
    RETURN jsonb_build_object('ok', true, 'running', true, 'timer_started_at', v_now);
  ELSE
    v_elapsed_hours := GREATEST(0, LEAST(12, ROUND(EXTRACT(EPOCH FROM (v_now - COALESCE(v_task.timer_started_at, v_now))) / 3600.0, 4)));
    IF v_elapsed_hours < 0.0003 AND EXTRACT(EPOCH FROM (v_now - COALESCE(v_task.timer_started_at, v_now))) >= 1 THEN
      v_elapsed_hours := 0.0003;
    END IF;
    UPDATE public.task_items
    SET is_timer_running = false,
        timer_started_at = NULL,
        actual_hours_spent = ROUND(COALESCE(actual_hours_spent, 0) + v_elapsed_hours, 4),
        updated_at = v_now
    WHERE id = p_task_id;
    RETURN jsonb_build_object('ok', true, 'running', false, 'added_hours', v_elapsed_hours);
  END IF;
END;
$function$;
