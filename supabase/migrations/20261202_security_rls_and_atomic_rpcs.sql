-- =============================================================================
-- Vivid Pulse / Qutb v3.1.0 — Security Hardening, Column Integrity & Atomic RPCs
-- Closes Deep Audit findings: C-04, H-04, H-08, M-02
-- Hardened for Supabase Postgres 17: private trigger helpers + SECURITY INVOKER RPCs
-- =============================================================================

-- 1. Database-level financial CHECK constraints & duplicate-credit prevention
ALTER TABLE public.contracts
  DROP CONSTRAINT IF EXISTS chk_contracts_total_amount_non_negative,
  ADD CONSTRAINT chk_contracts_total_amount_non_negative CHECK (total_amount >= 0);

ALTER TABLE public.payment_records
  DROP CONSTRAINT IF EXISTS chk_payment_records_amount_positive,
  ADD CONSTRAINT chk_payment_records_amount_positive CHECK (amount > 0);

ALTER TABLE public.bank_checks
  DROP CONSTRAINT IF EXISTS chk_bank_checks_amount_positive,
  ADD CONSTRAINT chk_bank_checks_amount_positive CHECK (amount > 0);

ALTER TABLE public.advance_requests
  DROP CONSTRAINT IF EXISTS chk_advance_requests_amount_positive,
  ADD CONSTRAINT chk_advance_requests_amount_positive CHECK (amount > 0);

-- Prevent duplicate confirmed payment records for the same bank check (eliminates double-credit races)
CREATE UNIQUE INDEX IF NOT EXISTS ux_payment_records_confirmed_bank_check
  ON public.payment_records (bank_check_id)
  WHERE bank_check_id IS NOT NULL AND is_confirmed = true;

-- 2. Column-level integrity triggers inside non-exposed `private` schema (Defense-in-Depth over RLS)

CREATE SCHEMA IF NOT EXISTS private;

CREATE OR REPLACE FUNCTION private.enforce_chat_message_integrity()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = ''
AS $$
DECLARE
  v_prof record;
BEGIN
  IF auth.role() = 'service_role'
     OR current_user IN ('postgres', 'supabase_admin')
     OR auth.uid() IS NULL THEN
    RETURN NEW; -- server-side / desktop sync
  END IF;

  IF (SELECT private.is_admin()) THEN
    RETURN NEW;
  END IF;

  SELECT id, full_name, role, is_active INTO v_prof
  FROM public.profiles
  WHERE id = (SELECT auth.uid());

  IF v_prof IS NULL OR NOT v_prof.is_active THEN
    RAISE EXCEPTION 'Unauthorized or inactive account';
  END IF;

  IF TG_OP = 'INSERT' THEN
    NEW.sender_id := v_prof.id;
    NEW.sender_name := v_prof.full_name;
    NEW.sender_role := v_prof.role;
    NEW.is_pinned := false;
    NEW.pinned_by := NULL;
    RETURN NEW;
  ELSIF TG_OP = 'UPDATE' THEN
    IF NEW.body IS DISTINCT FROM OLD.body
       OR NEW.sender_id IS DISTINCT FROM OLD.sender_id
       OR NEW.sender_name IS DISTINCT FROM OLD.sender_name
       OR NEW.sender_role IS DISTINCT FROM OLD.sender_role
       OR NEW.attachment_url IS DISTINCT FROM OLD.attachment_url
       OR NEW.attachment_name IS DISTINCT FROM OLD.attachment_name
       OR NEW.reply_to_id IS DISTINCT FROM OLD.reply_to_id
       OR NEW.room_id IS DISTINCT FROM OLD.room_id
       OR NEW.created_at IS DISTINCT FROM OLD.created_at THEN
      RAISE EXCEPTION 'Forbidden: cannot alter chat message content or sender identity';
    END IF;
    RETURN NEW;
  END IF;
  RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_enforce_chat_message_integrity ON public.chat_messages;
CREATE TRIGGER trg_enforce_chat_message_integrity
  BEFORE INSERT OR UPDATE ON public.chat_messages
  FOR EACH ROW EXECUTE FUNCTION private.enforce_chat_message_integrity();

CREATE OR REPLACE FUNCTION private.enforce_advance_request_insert()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = ''
AS $$
DECLARE
  v_prof record;
BEGIN
  IF auth.role() = 'service_role'
     OR current_user IN ('postgres', 'supabase_admin')
     OR auth.uid() IS NULL THEN
    RETURN NEW;
  END IF;

  IF NOT (SELECT private.is_admin()) THEN
    SELECT id, role, linked_entity_id, is_active INTO v_prof
    FROM public.profiles
    WHERE id = (SELECT auth.uid());

    IF v_prof IS NULL OR NOT v_prof.is_active THEN
      RAISE EXCEPTION 'Unauthorized';
    END IF;

    IF v_prof.role <> 'team_member' OR v_prof.linked_entity_id IS NULL THEN
      RAISE EXCEPTION 'Only active team members may request advances';
    END IF;

    NEW.requested_by_user_id := v_prof.id;
    NEW.team_member_id := v_prof.linked_entity_id;
    NEW.status := 'pending';
    NEW.admin_note := '';
    NEW.reviewed_by := NULL;
    NEW.reviewed_at := NULL;
  END IF;

  IF NEW.amount <= 0 OR NEW.amount > 100000 THEN
    RAISE EXCEPTION 'Invalid advance amount';
  END IF;
  RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_enforce_advance_request_insert ON public.advance_requests;
CREATE TRIGGER trg_enforce_advance_request_insert
  BEFORE INSERT ON public.advance_requests
  FOR EACH ROW EXECUTE FUNCTION private.enforce_advance_request_insert();

CREATE OR REPLACE FUNCTION private.enforce_task_item_column_rbac()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = ''
AS $$
DECLARE
  v_role text;
  v_max_rev int;
BEGIN
  IF auth.role() = 'service_role'
     OR current_user IN ('postgres', 'supabase_admin')
     OR auth.uid() IS NULL THEN
    RETURN NEW;
  END IF;

  v_role := (SELECT private.current_profile_role());

  IF v_role = 'admin' THEN
    RETURN NEW;
  ELSIF v_role = 'client' THEN
    IF NEW.title IS DISTINCT FROM OLD.title
       OR NEW.status IS DISTINCT FROM OLD.status
       OR NEW.progress_percentage IS DISTINCT FROM OLD.progress_percentage
       OR NEW.assigned_to_user_id IS DISTINCT FROM OLD.assigned_to_user_id
       OR NEW.contract_id IS DISTINCT FROM OLD.contract_id
       OR NEW.actual_hours_spent IS DISTINCT FROM OLD.actual_hours_spent
       OR NEW.max_free_revisions IS DISTINCT FROM OLD.max_free_revisions THEN
      RAISE EXCEPTION 'Forbidden: clients may only approve or submit revision feedback';
    END IF;

    v_max_rev := COALESCE(OLD.max_free_revisions, 3);
    IF NEW.current_revisions_count < OLD.current_revisions_count
       OR NEW.current_revisions_count > OLD.current_revisions_count + 1
       OR NEW.current_revisions_count > v_max_rev THEN
      RAISE EXCEPTION 'Revision limit exceeded or invalid revision counter';
    END IF;
    RETURN NEW;
  ELSIF v_role = 'team_member' THEN
    IF NEW.assigned_to_user_id IS DISTINCT FROM OLD.assigned_to_user_id
       OR NEW.contract_id IS DISTINCT FROM OLD.contract_id
       OR NEW.client_approved IS DISTINCT FROM OLD.client_approved
       OR NEW.max_free_revisions IS DISTINCT FROM OLD.max_free_revisions
       OR NEW.current_revisions_count IS DISTINCT FROM OLD.current_revisions_count THEN
      RAISE EXCEPTION 'Forbidden: restricted task fields';
    END IF;
    IF COALESCE(NEW.actual_hours_spent, 0) < COALESCE(OLD.actual_hours_spent, 0)
       OR (COALESCE(NEW.actual_hours_spent, 0) - COALESCE(OLD.actual_hours_spent, 0)) > 12 THEN
      RAISE EXCEPTION 'Invalid hours delta (must be between 0 and 12 per update)';
    END IF;
    RETURN NEW;
  END IF;

  RAISE EXCEPTION 'Forbidden';
END;
$$;

DROP TRIGGER IF EXISTS trg_enforce_task_item_column_rbac ON public.task_items;
CREATE TRIGGER trg_enforce_task_item_column_rbac
  BEFORE UPDATE ON public.task_items
  FOR EACH ROW EXECUTE FUNCTION private.enforce_task_item_column_rbac();

-- 3. Atomic SECURITY INVOKER RPCs for Checks & Stopwatch (enforces RLS natively, zero SECURITY DEFINER exposure)

CREATE OR REPLACE FUNCTION public.settle_bank_check_atomic(p_check_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = ''
AS $$
DECLARE
  v_chk public.bank_checks%rowtype;
  v_valid_contract_id uuid;
  v_existing_pay_id uuid;
  v_now timestamptz := now();
BEGIN
  IF NOT (SELECT private.is_admin()) THEN
    RAISE EXCEPTION 'Admin access required';
  END IF;

  SELECT * INTO v_chk FROM public.bank_checks WHERE id = p_check_id FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'الشيك غير موجود.');
  END IF;
  IF v_chk.amount <= 0 THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'لا يمكن تحصيل شيك بقيمة صفر أو سالبة.');
  END IF;

  SELECT id INTO v_valid_contract_id
  FROM public.contracts
  WHERE id = v_chk.contract_id AND client_id = v_chk.client_id AND status <> 4;

  SELECT id INTO v_existing_pay_id
  FROM public.payment_records
  WHERE bank_check_id = p_check_id
  ORDER BY updated_at DESC NULLS LAST, payment_date DESC NULLS LAST
  LIMIT 1
  FOR UPDATE;

  IF v_existing_pay_id IS NOT NULL THEN
    UPDATE public.payment_records
    SET client_id = v_chk.client_id,
        contract_id = v_valid_contract_id,
        amount = v_chk.amount,
        payment_date = v_now,
        is_confirmed = true,
        notes = 'تم تحصيل الشيك وتأكيد الدفعة ذرّياً',
        updated_at = v_now
    WHERE id = v_existing_pay_id;
  ELSE
    INSERT INTO public.payment_records (
      id, client_id, contract_id, bank_check_id, amount,
      payment_date, method, reference_number, notes, is_confirmed, updated_at
    ) VALUES (
      gen_random_uuid(), v_chk.client_id, v_valid_contract_id, p_check_id, v_chk.amount,
      v_now, 4, 'شيك ' || v_chk.check_number || ' - ' || v_chk.bank_name,
      'تم تحصيل الشيك وقيد الدفعة تلقائياً', true, v_now
    );
  END IF;

  UPDATE public.bank_checks
  SET status = 3, contract_id = v_valid_contract_id, updated_at = v_now
  WHERE id = p_check_id;

  RETURN jsonb_build_object('ok', true, 'msg', 'تم تحصيل الشيك #' || v_chk.check_number || ' وقيد الدفعة ذرّياً بنجاح.');
END;
$$;

CREATE OR REPLACE FUNCTION public.revert_bank_check_atomic(
  p_check_id uuid,
  p_target_status int,
  p_reason text DEFAULT NULL
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = ''
AS $$
DECLARE
  v_chk public.bank_checks%rowtype;
  v_now timestamptz := now();
  v_rev_count int := 0;
BEGIN
  IF NOT (SELECT private.is_admin()) THEN
    RAISE EXCEPTION 'Admin access required';
  END IF;
  IF p_target_status NOT IN (1, 2, 4) THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'حالة الشيك المطلوبة غير صالحة.');
  END IF;

  SELECT * INTO v_chk FROM public.bank_checks WHERE id = p_check_id FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'الشيك غير موجود.');
  END IF;

  UPDATE public.bank_checks
  SET status = p_target_status,
      notes = CASE WHEN coalesce(trim(p_reason), '') <> ''
                   THEN coalesce(notes, '') || E'\n[تعديل حالة]: ' || trim(p_reason)
                   ELSE notes END,
      updated_at = v_now
  WHERE id = p_check_id;

  UPDATE public.payment_records
  SET is_confirmed = false,
      notes = coalesce(notes, '') || ' | عكس قيد تلقائي ذرّي بعد تغيير حالة الشيك',
      updated_at = v_now
  WHERE bank_check_id = p_check_id AND is_confirmed = true;

  GET DIAGNOSTICS v_rev_count = ROW_COUNT;
  RETURN jsonb_build_object('ok', true, 'reversedCount', v_rev_count, 'msg', 'تم تعديل حالة الشيك وعكس القيود المرتبطة ذرّياً.');
END;
$$;

CREATE OR REPLACE FUNCTION public.toggle_task_stopwatch_atomic(p_task_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = ''
AS $$
DECLARE
  v_role text;
  v_linked uuid;
  v_task public.task_items%rowtype;
  v_now timestamptz := now();
  v_elapsed_hours numeric(10,2);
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
    UPDATE public.task_items
    SET is_timer_running = true,
        timer_started_at = v_now,
        status = CASE WHEN status = 1 THEN 2 ELSE status END,
        updated_at = v_now
    WHERE id = p_task_id;
    RETURN jsonb_build_object('ok', true, 'running', true);
  ELSE
    v_elapsed_hours := GREATEST(0, LEAST(12, ROUND(EXTRACT(EPOCH FROM (v_now - COALESCE(v_task.timer_started_at, v_now))) / 3600.0, 2)));
    UPDATE public.task_items
    SET is_timer_running = false,
        timer_started_at = NULL,
        actual_hours_spent = ROUND(COALESCE(actual_hours_spent, 0) + v_elapsed_hours, 2),
        updated_at = v_now
    WHERE id = p_task_id;
    RETURN jsonb_build_object('ok', true, 'running', false, 'added_hours', v_elapsed_hours);
  END IF;
END;
$$;

REVOKE ALL ON FUNCTION private.enforce_chat_message_integrity() FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION private.enforce_advance_request_insert() FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION private.enforce_task_item_column_rbac() FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION private.enforce_chat_message_integrity() TO authenticated;
GRANT EXECUTE ON FUNCTION private.enforce_advance_request_insert() TO authenticated;
GRANT EXECUTE ON FUNCTION private.enforce_task_item_column_rbac() TO authenticated;

REVOKE ALL ON FUNCTION public.settle_bank_check_atomic(uuid) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.revert_bank_check_atomic(uuid, int, text) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.toggle_task_stopwatch_atomic(uuid) FROM PUBLIC, anon;

GRANT EXECUTE ON FUNCTION public.settle_bank_check_atomic(uuid) TO authenticated;
GRANT EXECUTE ON FUNCTION public.revert_bank_check_atomic(uuid, int, text) TO authenticated;
GRANT EXECUTE ON FUNCTION public.toggle_task_stopwatch_atomic(uuid) TO authenticated;
