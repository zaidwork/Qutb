-- =============================================================================
-- Vivid Pulse / Qutb v3.6.0 — Security Hardening, Persistent Sign-In Lockout,
-- Trigger Hardening & SHA-256 Electronic Signatures
-- Closes Audit Findings: SEC-01, SEC-05, LOG-06
-- =============================================================================

CREATE SCHEMA IF NOT EXISTS private;

-- 1. [SEC-01] Persistent server-side brute-force throttle & exponential lockout
--    for desktop_account_signin (isolated in non-exposed `private` schema).
CREATE TABLE IF NOT EXISTS private.desktop_signin_throttle (
  bucket_key text PRIMARY KEY,
  failed_attempts integer NOT NULL DEFAULT 0,
  locked_until timestamptz NULL,
  last_attempt_at timestamptz NOT NULL DEFAULT timezone('utc', now()),
  updated_at timestamptz NOT NULL DEFAULT timezone('utc', now())
);

CREATE INDEX IF NOT EXISTS idx_desktop_signin_throttle_updated_at
  ON private.desktop_signin_throttle (updated_at);

REVOKE ALL ON TABLE private.desktop_signin_throttle FROM PUBLIC, anon, authenticated;

CREATE OR REPLACE FUNCTION public.check_desktop_signin_throttle(
  p_account_id uuid,
  p_client_ip text
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = private, pg_temp
AS $function$
DECLARE
  v_now timestamptz := timezone('utc', now());
  v_acct_key text := 'acct:' || COALESCE(p_account_id::text, 'none');
  v_ip_key text := 'ip:' || COALESCE(NULLIF(trim(p_client_ip), ''), 'unknown');
  v_acct private.desktop_signin_throttle%rowtype;
  v_ip private.desktop_signin_throttle%rowtype;
  v_wait_acct integer := 0;
  v_wait_ip integer := 0;
  v_wait integer := 0;
BEGIN
  SELECT * INTO v_acct
  FROM private.desktop_signin_throttle
  WHERE bucket_key = v_acct_key;

  IF FOUND AND v_acct.locked_until IS NOT NULL AND v_acct.locked_until > v_now THEN
    v_wait_acct := GREATEST(1, CEIL(EXTRACT(EPOCH FROM (v_acct.locked_until - v_now)))::integer);
  END IF;

  SELECT * INTO v_ip
  FROM private.desktop_signin_throttle
  WHERE bucket_key = v_ip_key;

  IF FOUND AND v_ip.locked_until IS NOT NULL AND v_ip.locked_until > v_now THEN
    v_wait_ip := GREATEST(1, CEIL(EXTRACT(EPOCH FROM (v_ip.locked_until - v_now)))::integer);
  END IF;

  v_wait := GREATEST(v_wait_acct, v_wait_ip);
  IF v_wait > 0 THEN
    RETURN jsonb_build_object(
      'allowed', false,
      'retry_after_seconds', v_wait,
      'scope', CASE WHEN v_wait_acct >= v_wait_ip THEN 'account' ELSE 'ip' END
    );
  END IF;

  RETURN jsonb_build_object(
    'allowed', true,
    'retry_after_seconds', 0,
    'scope', 'none'
  );
END;
$function$;

REVOKE ALL ON FUNCTION public.check_desktop_signin_throttle(uuid, text) FROM PUBLIC, anon, authenticated;
GRANT EXECUTE ON FUNCTION public.check_desktop_signin_throttle(uuid, text) TO service_role;

CREATE OR REPLACE FUNCTION public.record_desktop_signin_attempt(
  p_account_id uuid,
  p_client_ip text,
  p_success boolean
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = private, pg_temp
AS $function$
DECLARE
  v_now timestamptz := timezone('utc', now());
  v_acct_key text := 'acct:' || COALESCE(p_account_id::text, 'none');
  v_ip_key text := 'ip:' || COALESCE(NULLIF(trim(p_client_ip), ''), 'unknown');
  v_acct_fails integer := 0;
  v_ip_fails integer := 0;
  v_acct_lock timestamptz := NULL;
  v_ip_lock timestamptz := NULL;
  v_retry integer := 0;
BEGIN
  IF p_success THEN
    IF p_account_id IS NOT NULL THEN
      DELETE FROM private.desktop_signin_throttle
      WHERE bucket_key = v_acct_key;
    END IF;
    RETURN jsonb_build_object('locked', false, 'failed_attempts', 0, 'retry_after_seconds', 0);
  END IF;

  -- Increment account failure bucket (resets window after 30 minutes of inactivity)
  IF p_account_id IS NOT NULL THEN
    INSERT INTO private.desktop_signin_throttle (bucket_key, failed_attempts, locked_until, last_attempt_at, updated_at)
    VALUES (v_acct_key, 1, NULL, v_now, v_now)
    ON CONFLICT (bucket_key) DO UPDATE
    SET failed_attempts = CASE
          WHEN private.desktop_signin_throttle.last_attempt_at < (v_now - INTERVAL '30 minutes')
               AND (private.desktop_signin_throttle.locked_until IS NULL OR private.desktop_signin_throttle.locked_until <= v_now)
            THEN 1
          ELSE private.desktop_signin_throttle.failed_attempts + 1
        END,
        last_attempt_at = v_now,
        updated_at = v_now
    RETURNING failed_attempts INTO v_acct_fails;

    IF v_acct_fails >= 10 THEN
      v_acct_lock := v_now + INTERVAL '60 minutes';
    ELSIF v_acct_fails >= 8 THEN
      v_acct_lock := v_now + INTERVAL '30 minutes';
    ELSIF v_acct_fails >= 5 THEN
      v_acct_lock := v_now + INTERVAL '15 minutes';
    END IF;

    IF v_acct_lock IS NOT NULL THEN
      UPDATE private.desktop_signin_throttle
      SET locked_until = GREATEST(COALESCE(locked_until, v_now), v_acct_lock),
          updated_at = v_now
      WHERE bucket_key = v_acct_key;
    END IF;
  END IF;

  -- Increment IP bucket (protects against credential stuffing across multiple accounts)
  INSERT INTO private.desktop_signin_throttle (bucket_key, failed_attempts, locked_until, last_attempt_at, updated_at)
  VALUES (v_ip_key, 1, NULL, v_now, v_now)
  ON CONFLICT (bucket_key) DO UPDATE
  SET failed_attempts = CASE
        WHEN private.desktop_signin_throttle.last_attempt_at < (v_now - INTERVAL '15 minutes')
             AND (private.desktop_signin_throttle.locked_until IS NULL OR private.desktop_signin_throttle.locked_until <= v_now)
          THEN 1
        ELSE private.desktop_signin_throttle.failed_attempts + 1
      END,
      last_attempt_at = v_now,
      updated_at = v_now
  RETURNING failed_attempts INTO v_ip_fails;

  IF v_ip_fails >= 15 THEN
    v_ip_lock := v_now + INTERVAL '15 minutes';
    UPDATE private.desktop_signin_throttle
    SET locked_until = GREATEST(COALESCE(locked_until, v_now), v_ip_lock),
        updated_at = v_now
    WHERE bucket_key = v_ip_key;
  END IF;

  -- Opportunistic pruning of stale buckets older than 7 days
  DELETE FROM private.desktop_signin_throttle
  WHERE updated_at < (v_now - INTERVAL '7 days');

  IF v_acct_lock IS NOT NULL OR v_ip_lock IS NOT NULL THEN
    v_retry := GREATEST(
      COALESCE(CEIL(EXTRACT(EPOCH FROM (v_acct_lock - v_now)))::integer, 0),
      COALESCE(CEIL(EXTRACT(EPOCH FROM (v_ip_lock - v_now)))::integer, 0)
    );
  END IF;

  RETURN jsonb_build_object(
    'locked', (v_retry > 0),
    'failed_attempts', v_acct_fails,
    'retry_after_seconds', v_retry
  );
END;
$function$;

REVOKE ALL ON FUNCTION public.record_desktop_signin_attempt(uuid, text, boolean) FROM PUBLIC, anon, authenticated;
GRANT EXECUTE ON FUNCTION public.record_desktop_signin_attempt(uuid, text, boolean) TO service_role;

-- 2. [SEC-05] Harden integrity triggers: enforce explicit JWT role claim and remove blanket null-uid bypass
CREATE OR REPLACE FUNCTION private.enforce_chat_message_integrity()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = ''
AS $$
DECLARE
  v_prof record;
BEGIN
  IF COALESCE((SELECT auth.jwt() ->> 'role'), '') = 'service_role'
     OR current_user IN ('postgres', 'supabase_admin') THEN
    RETURN NEW; -- explicit service_role / DB maintenance only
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

CREATE OR REPLACE FUNCTION private.enforce_advance_request_insert()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = ''
AS $$
DECLARE
  v_prof record;
BEGIN
  IF COALESCE((SELECT auth.jwt() ->> 'role'), '') = 'service_role'
     OR current_user IN ('postgres', 'supabase_admin') THEN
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

CREATE OR REPLACE FUNCTION private.enforce_task_item_column_rbac()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = ''
AS $$
DECLARE
  v_role text;
  v_max_rev int;
BEGIN
  IF COALESCE((SELECT auth.jwt() ->> 'role'), '') = 'service_role'
     OR current_user IN ('postgres', 'supabase_admin') THEN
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

-- 3. [LOG-06] Upgrade sign_client_contract_atomic receipt digest from truncated MD5 to native SHA-256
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

  v_code := 'VP-SIG-' || upper(substr(encode(
    pg_catalog.sha256(
      convert_to(
        p_contract_id::text || ':' || v_clean_name || ':' || extract(epoch from v_now)::text || ':' || coalesce((SELECT auth.uid())::text, 'srv'),
        'UTF8'
      )
    ),
    'hex'
  ), 1, 12));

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
