-- =============================================================================
-- Vivid Pulse / Qutb v3.4.0 — Electronic Contract Signatures & Atomic Deliverable Approvals
-- 1. Add electronic signature columns on public.contracts
-- 2. Add public.sign_client_contract_atomic(p_contract_id, p_signer_name)
-- 3. Add public.review_client_deliverable_atomic(p_task_id, p_approve, p_feedback)
-- =============================================================================

ALTER TABLE public.contracts
  ADD COLUMN IF NOT EXISTS client_signed_name text NOT NULL DEFAULT '',
  ADD COLUMN IF NOT EXISTS client_signed_at timestamptz NULL,
  ADD COLUMN IF NOT EXISTS client_signature_code text NOT NULL DEFAULT '';

-- 1. توقيع العميل الإلكتروني الموثّق على العقد (محمي بهوية العميل الفعلية ومنع التعديل بعد التوقيع)
CREATE OR REPLACE FUNCTION public.sign_client_contract_atomic(
  p_contract_id uuid,
  p_signer_name text
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $function$
DECLARE
  v_role text;
  v_linked uuid;
  v_contract public.contracts%rowtype;
  v_clean_name text := trim(coalesce(p_signer_name, ''));
  v_now timestamptz := now();
  v_code text;
BEGIN
  v_role := private.current_profile_role();
  v_linked := private.current_linked_entity_id();

  IF v_role IS NULL OR v_role NOT IN ('client', 'admin') THEN
    RAISE EXCEPTION 'Unauthorized';
  END IF;

  IF char_length(v_clean_name) < 2 OR char_length(v_clean_name) > 120 THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'يرجى كتابة الاسم الكامل للموقّع (حرفان على الأقل).');
  END IF;

  SELECT * INTO v_contract FROM public.contracts WHERE id = p_contract_id FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'العقد غير موجود.');
  END IF;

  IF v_role = 'client' AND v_contract.client_id IS DISTINCT FROM v_linked THEN
    RAISE EXCEPTION 'Forbidden';
  END IF;

  IF v_contract.status = 4 THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'لا يمكن توقيع عقد ملغي.');
  END IF;

  IF v_contract.client_signed_at IS NOT NULL THEN
    RETURN jsonb_build_object(
      'ok', true,
      'already_signed', true,
      'signed_name', v_contract.client_signed_name,
      'signed_at', v_contract.client_signed_at,
      'signature_code', v_contract.client_signature_code,
      'msg', 'تم توقيع هذا العقد إلكترونياً مسبقاً.'
    );
  END IF;

  v_code := 'VP-SIG-' || upper(substr(md5(p_contract_id::text || ':' || v_clean_name || ':' || extract(epoch from v_now)::text), 1, 8));

  UPDATE public.contracts
  SET client_signed_name = v_clean_name,
      client_signed_at = v_now,
      client_signature_code = v_code,
      status = CASE WHEN status = 1 THEN 2 ELSE status END,
      updated_at = v_now
  WHERE id = p_contract_id;

  RETURN jsonb_build_object(
    'ok', true,
    'already_signed', false,
    'signed_name', v_clean_name,
    'signed_at', v_now,
    'signature_code', v_code,
    'msg', 'تم توقيع واعتماد العقد إلكترونياً بنجاح.'
  );
END;
$function$;

REVOKE ALL ON FUNCTION public.sign_client_contract_atomic(uuid, text) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.sign_client_contract_atomic(uuid, text) TO authenticated;

-- 2. اعتماد أو طلب تعديل مخرج مهمة من العميل مع حساب جولات التعديل المجانية تلقائياً وبأمان ذرّي
CREATE OR REPLACE FUNCTION public.review_client_deliverable_atomic(
  p_task_id uuid,
  p_approve boolean,
  p_feedback text DEFAULT ''
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $function$
DECLARE
  v_role text;
  v_linked uuid;
  v_task public.task_items%rowtype;
  v_contract_client uuid;
  v_clean_fb text := trim(coalesce(p_feedback, ''));
  v_now timestamptz := now();
  v_next_revs int;
  v_elapsed numeric(12,4) := 0;
BEGIN
  v_role := private.current_profile_role();
  v_linked := private.current_linked_entity_id();

  IF v_role IS NULL OR v_role NOT IN ('client', 'admin') THEN
    RAISE EXCEPTION 'Unauthorized';
  END IF;

  SELECT * INTO v_task FROM public.task_items WHERE id = p_task_id FOR UPDATE;
  IF NOT FOUND THEN
    RETURN jsonb_build_object('ok', false, 'msg', 'المهمة غير موجودة.');
  END IF;

  IF v_task.contract_id IS NOT NULL THEN
    SELECT client_id INTO v_contract_client FROM public.contracts WHERE id = v_task.contract_id;
  END IF;

  IF v_role = 'client' AND (v_contract_client IS NULL OR v_contract_client IS DISTINCT FROM v_linked) THEN
    RAISE EXCEPTION 'Forbidden';
  END IF;

  IF p_approve THEN
    IF COALESCE(v_task.is_timer_running, false) THEN
      v_elapsed := GREATEST(0, LEAST(12, ROUND(EXTRACT(EPOCH FROM (v_now - COALESCE(v_task.timer_started_at, v_now))) / 3600.0, 4)));
    END IF;
    UPDATE public.task_items
    SET client_approved = true,
        client_feedback = CASE WHEN v_clean_fb = '' THEN 'معتمد من العميل' ELSE v_clean_fb END,
        status = 4,
        progress_percentage = 100,
        completed_at = COALESCE(completed_at, v_now),
        is_timer_running = false,
        timer_started_at = NULL,
        actual_hours_spent = ROUND(COALESCE(actual_hours_spent, 0) + v_elapsed, 4),
        updated_at = v_now
    WHERE id = p_task_id;

    RETURN jsonb_build_object(
      'ok', true,
      'approved', true,
      'revisions_count', v_task.current_revisions_count,
      'max_free_revisions', v_task.max_free_revisions,
      'msg', 'تم اعتماد المخرج بنجاح وإكمال المرحلة.'
    );
  ELSE
    IF v_clean_fb = '' THEN
      RETURN jsonb_build_object('ok', false, 'msg', 'يرجى كتابة ملاحظات التعديل المطلوب أولاً.');
    END IF;

    v_next_revs := COALESCE(v_task.current_revisions_count, 0) + 1;
    IF v_next_revs > COALESCE(v_task.max_free_revisions, 2) AND v_role = 'client' THEN
      RETURN jsonb_build_object(
        'ok', false,
        'revisions_exceeded', true,
        'revisions_count', v_task.current_revisions_count,
        'max_free_revisions', v_task.max_free_revisions,
        'msg', 'تم استنفاد جولات التعديل المجانية المتفق عليها — يرجى التواصل مع الإدارة عبر المحادثة.'
      );
    END IF;

    UPDATE public.task_items
    SET client_approved = false,
        client_feedback = v_clean_fb,
        current_revisions_count = v_next_revs,
        status = 2,
        progress_percentage = LEAST(85, COALESCE(progress_percentage, 80)),
        completed_at = NULL,
        updated_at = v_now
    WHERE id = p_task_id;

    RETURN jsonb_build_object(
      'ok', true,
      'approved', false,
      'revisions_count', v_next_revs,
      'max_free_revisions', v_task.max_free_revisions,
      'revisions_exceeded', v_next_revs > COALESCE(v_task.max_free_revisions, 2),
      'msg', format('تم إرسال طلب التعديل للفريق (جولة %s من %s).', v_next_revs, v_task.max_free_revisions)
    );
  END IF;
END;
$function$;

REVOKE ALL ON FUNCTION public.review_client_deliverable_atomic(uuid, boolean, text) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.review_client_deliverable_atomic(uuid, boolean, text) TO authenticated;
