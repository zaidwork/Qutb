import "jsr:@supabase/functions-js/edge-runtime.d.ts";
import { createClient } from "npm:@supabase/supabase-js@2";

const DEFAULT_ALLOWED_ORIGINS = [
  "https://vivid-pulsee.netlify.app",
  "http://localhost:5173",
  "http://127.0.0.1:5173",
];

function resolveCorsHeaders(req?: Request): Record<string, string> {
  const configured = (Deno.env.get("ALLOWED_PORTAL_ORIGINS") ?? "")
    .split(",")
    .map((o) => o.trim())
    .filter(Boolean);
  const allowedSet = new Set([...DEFAULT_ALLOWED_ORIGINS, ...configured]);
  const origin = req?.headers.get("origin") ?? "";
  const isLocalDev = /^http:\/\/(localhost|127\.0\.0\.1|192\.168\.\d+\.\d+)(:\d+)?$/i.test(origin);
  const allowOrigin = origin && (allowedSet.has(origin) || isLocalDev)
    ? origin
    : "https://vivid-pulsee.netlify.app";
  return {
    "Access-Control-Allow-Origin": allowOrigin,
    "Vary": "Origin",
    "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type, x-bootstrap-secret, x-region",
    "Access-Control-Allow-Methods": "POST, OPTIONS",
  };
}

const UUID_REGEX = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const ROSTER_RATE_WINDOW_MS = 60_000;
const ROSTER_MAX_REQ_PER_MIN = 30;
const LOCAL_FAIL_WINDOW_MS = 15 * 60_000;
const LOCAL_MAX_ACCT_FAILS = 5;
const LOCAL_MAX_IP_FAILS = 15;
const rosterRateMap = new Map<string, { count: number; resetAt: number }>();
const localFailMap = new Map<string, { count: number; lockedUntil: number; lastAt: number }>();

function pruneRateMap<T extends { resetAt?: number; lastAt?: number; lockedUntil?: number }>(
  map: Map<string, T>,
  maxEntries = 1000
): void {
  if (map.size <= maxEntries) return;
  const now = Date.now();
  for (const [k, v] of map.entries()) {
    const expired =
      (typeof v.resetAt === "number" && now >= v.resetAt) ||
      (typeof v.lastAt === "number" && now - v.lastAt > LOCAL_FAIL_WINDOW_MS && (v.lockedUntil ?? 0) <= now);
    if (expired) map.delete(k);
  }
}

function checkRosterIpRate(ipHash: string): boolean {
  pruneRateMap(rosterRateMap);
  const now = Date.now();
  const entry = rosterRateMap.get(ipHash);
  if (!entry || now >= entry.resetAt) {
    rosterRateMap.set(ipHash, { count: 1, resetAt: now + ROSTER_RATE_WINDOW_MS });
    return true;
  }
  if (entry.count >= ROSTER_MAX_REQ_PER_MIN) return false;
  entry.count += 1;
  return true;
}

function checkLocalThrottle(accountId: string, ipHash: string): { allowed: boolean; retryAfter: number } {
  const now = Date.now();
  const acct = localFailMap.get(`acct:${accountId}`);
  const ip = localFailMap.get(`ip:${ipHash}`);
  const waitAcct = acct && acct.lockedUntil > now ? Math.ceil((acct.lockedUntil - now) / 1000) : 0;
  const waitIp = ip && ip.lockedUntil > now ? Math.ceil((ip.lockedUntil - now) / 1000) : 0;
  const retryAfter = Math.max(waitAcct, waitIp);
  return { allowed: retryAfter === 0, retryAfter };
}

function recordLocalFailure(accountId: string, ipHash: string, success: boolean): void {
  pruneRateMap(localFailMap);
  const now = Date.now();
  if (success) {
    localFailMap.delete(`acct:${accountId}`);
    return;
  }
  const bump = (key: string, maxFails: number) => {
    const prev = localFailMap.get(key);
    const stale = !prev || (now - prev.lastAt > LOCAL_FAIL_WINDOW_MS && prev.lockedUntil <= now);
    const nextCount = stale ? 1 : prev.count + 1;
    const lockedUntil = nextCount >= maxFails ? Math.max(prev?.lockedUntil ?? 0, now + LOCAL_FAIL_WINDOW_MS) : (prev?.lockedUntil ?? 0);
    localFailMap.set(key, { count: nextCount, lockedUntil, lastAt: now });
  };
  if (UUID_REGEX.test(accountId)) bump(`acct:${accountId}`, LOCAL_MAX_ACCT_FAILS);
  bump(`ip:${ipHash}`, LOCAL_MAX_IP_FAILS);
}

async function computeClientIpHash(req: Request, salt: string): Promise<string> {
  const rawIp =
    (req.headers.get("cf-connecting-ip") ??
      req.headers.get("x-real-ip") ??
      (req.headers.get("x-forwarded-for") ?? "").split(",")[0] ??
      "unknown").trim() || "unknown";
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`${salt}|${rawIp}`));
  return Array.from(new Uint8Array(digest))
    .slice(0, 16)
    .map((b) => b.toString(16).padStart(2, "0"))
    .join("");
}

async function constantTimeEquals(a: string, b: string): Promise<boolean> {
  if (!a || !b) return false;
  const enc = new TextEncoder();
  const [hashA, hashB] = await Promise.all([
    crypto.subtle.digest("SHA-256", enc.encode(a)),
    crypto.subtle.digest("SHA-256", enc.encode(b)),
  ]);
  const bytesA = new Uint8Array(hashA);
  const bytesB = new Uint8Array(hashB);
  let diff = 0;
  for (let i = 0; i < bytesA.length; i++) {
    diff |= bytesA[i] ^ bytesB[i];
  }
  return diff === 0;
}

function normalizeCustomEmail(raw: unknown, role: string): string {
  const cleaned = String(raw ?? "").trim().toLowerCase();
  if (!cleaned || /\s/.test(cleaned)) return "";
  const fallbackDomain =
    role === "admin"
      ? "admin.agencyos.local"
      : role === "client"
      ? "client.agencyos.local"
      : "team.agencyos.local";
  if (!cleaned.includes("@")) {
    return `${cleaned}@${fallbackDomain}`;
  }
  const parts = cleaned.split("@");
  if (parts.length !== 2 || !parts[0] || !parts[1]) return "";
  const [local, domain] = parts;
  return `${local}@${domain.includes(".") ? domain : `${domain}.local`}`;
}

Deno.serve(async (req: Request) => {
  const corsHeaders = resolveCorsHeaders(req);
  const jsonResponse = (payload: unknown, status = 200): Response =>
    new Response(JSON.stringify(payload), {
      status,
      headers: {
        ...corsHeaders,
        "Content-Type": "application/json; charset=utf-8",
        "Cache-Control": "no-store",
      },
    });

  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  if (req.method !== "POST") {
    return jsonResponse({ ok: false, message: "طريقة الطلب غير مدعومة." }, 405);
  }

  const supabaseUrl = Deno.env.get("SUPABASE_URL") ?? "";
  const serviceRoleKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY") ?? "";
  if (!supabaseUrl || !serviceRoleKey) {
    return jsonResponse({ ok: false, message: "إعدادات الخادم السحابي ناقصة." }, 500);
  }

  const adminClient = createClient(supabaseUrl, serviceRoleKey, {
    auth: { autoRefreshToken: false, persistSession: false },
  });

  let body: Record<string, unknown>;
  try {
    body = await req.json();
  } catch {
    return jsonResponse({ ok: false, message: "بيانات الطلب JSON غير صالحة." }, 400);
  }

  const action = String(body.action ?? "");

  // Non-PII portal setup readiness status (used by desktop Control Center before login)
  if (action === "portal_status") {
    const { count: adminCount, error: aErr } = await adminClient
      .from("profiles")
      .select("id", { count: "exact", head: true })
      .eq("role", "admin")
      .eq("is_active", true);

    if (aErr) {
      return jsonResponse({ ok: false, message: "تعذر فحص حالة البوابة." }, 500);
    }

    const hasAdmin = (adminCount ?? 0) > 0;
    const expectedSecret = (Deno.env.get("AGENCY_BOOTSTRAP_SECRET") ?? "").trim();
    const bootstrapSecretConfigured = !hasAdmin && Boolean(expectedSecret);
    return jsonResponse({
      ok: true,
      has_admin: hasAdmin,
      profiles_count: hasAdmin ? 1 : 0,
      bootstrap_secret_configured: bootstrapSecretConfigured,
    });
  }

  // Active Desktop account directory (Admin + Team Members ONLY — zero clients, zero emails, zero secrets)
  if (action === "desktop_login_roster") {
    const ipHash = await computeClientIpHash(req, supabaseUrl);
    if (!checkRosterIpRate(ipHash)) {
      return jsonResponse({ ok: false, message: "تم تجاوز حد طلبات عرض الحسابات؛ يرجى الانتظار دقيقة." }, 429);
    }
    const [{ data: profs, error: pErr }, { data: members }] = await Promise.all([
      adminClient
        .from("profiles")
        .select("id, full_name, role, linked_entity_id, email, created_at")
        .eq("is_active", true)
        .in("role", ["admin", "team_member"])
        .order("created_at", { ascending: true }),
      adminClient
        .from("team_members")
        .select("id, email, role_type, custom_role_title, is_active")
        .eq("is_active", true),
    ]);

    if (pErr) {
      return jsonResponse({ ok: false, message: "تعذر تحميل قائمة الحسابات المتاحة." }, 500);
    }

    const memberById = new Map<string, { role_type?: number; custom_role_title?: string }>();
    const memberByEmail = new Map<string, { role_type?: number; custom_role_title?: string }>();
    for (const m of members ?? []) {
      if (m.id) memberById.set(String(m.id), m);
      if (m.email) memberByEmail.set(String(m.email).trim().toLowerCase(), m);
    }

    const roleTypeArabic = (rt?: number): string => {
      switch (rt) {
        case 1: return "المدير العام";
        case 2: return "مبرمج";
        case 3: return "مصمم";
        case 4: return "مونتير";
        case 5: return "مدير مشاريع";
        default: return "عضو فريق";
      }
    };

    const accounts = (profs ?? [])
      .map((p) => {
        const linked = p.linked_entity_id ? memberById.get(String(p.linked_entity_id)) : undefined;
        const bySelfId = memberById.get(String(p.id));
        const byMail = p.email ? memberByEmail.get(String(p.email).trim().toLowerCase()) : undefined;
        const mem = linked ?? bySelfId ?? byMail;
        const customTitle = String(mem?.custom_role_title ?? "").trim();
        const roleTitle = customTitle
          ? customTitle
          : p.role === "admin"
          ? "المدير العام (إدارة)"
          : roleTypeArabic(mem?.role_type);
        return {
          id: p.id,
          full_name: String(p.full_name ?? "").trim() || (p.role === "admin" ? "المدير العام" : "عضو فريق"),
          role: p.role,
          role_title: roleTitle,
          linked_entity_id: p.linked_entity_id ?? null,
        };
      })
      .sort((a, b) => {
        if (a.role !== b.role) return a.role === "admin" ? -1 : 1;
        return a.full_name.localeCompare(b.full_name, "ar");
      });

    return jsonResponse({ ok: true, accounts });
  }

  // Server-resolved password sign-in by account_id (with persistent DB + isolate brute-force lockout)
  if (action === "desktop_account_signin") {
    const accountId = String(body.account_id ?? "").trim();
    const password = String(body.password ?? "");
    if (!UUID_REGEX.test(accountId)) {
      return jsonResponse({ ok: false, message: "يرجى اختيار حساب صالح أولاً." }, 400);
    }

    const ipHash = await computeClientIpHash(req, supabaseUrl);
    const localCheck = checkLocalThrottle(accountId, ipHash);
    if (!localCheck.allowed) {
      const waitMins = Math.max(1, Math.ceil(localCheck.retryAfter / 60));
      return jsonResponse(
        {
          ok: false,
          locked: true,
          retry_after_seconds: localCheck.retryAfter,
          message: `تم قفل محاولات الدخول مؤقتاً بسبب تكرار كلمات المرور الخاطئة. يرجى الانتظار ${waitMins} دقيقة.`,
        },
        429
      );
    }

    // Persistent Postgres throttle check across isolates and cold starts
    const { data: throttleRes, error: throttleErr } = await adminClient.rpc("check_desktop_signin_throttle", {
      p_account_id: accountId,
      p_client_ip: ipHash,
    });
    if (!throttleErr && throttleRes && throttleRes.allowed === false) {
      const retrySec = Number(throttleRes.retry_after_seconds ?? 900);
      const waitMins = Math.max(1, Math.ceil(retrySec / 60));
      return jsonResponse(
        {
          ok: false,
          locked: true,
          retry_after_seconds: retrySec,
          message: `تم قفل محاولات الدخول مؤقتاً بسبب تكرار كلمات المرور الخاطئة. يرجى الانتظار ${waitMins} دقيقة.`,
        },
        429
      );
    }

    const recordFailure = async (): Promise<{ locked: boolean; retryAfter: number }> => {
      recordLocalFailure(accountId, ipHash, false);
      const { data: rec } = await adminClient.rpc("record_desktop_signin_attempt", {
        p_account_id: accountId,
        p_client_ip: ipHash,
        p_success: false,
      });
      return {
        locked: Boolean(rec?.locked),
        retryAfter: Number(rec?.retry_after_seconds ?? 0),
      };
    };

    if (!password || password.length < 6 || password.length > 128) {
      const failState = await recordFailure();
      if (failState.locked && failState.retryAfter > 0) {
        const waitMins = Math.max(1, Math.ceil(failState.retryAfter / 60));
        return jsonResponse(
          {
            ok: false,
            locked: true,
            retry_after_seconds: failState.retryAfter,
            message: `تم قفل الحساب مؤقتاً لحمايته بعد عدة محاولات خاطئة. حاول مجدداً بعد ${waitMins} دقيقة.`,
          },
          429
        );
      }
      return jsonResponse({ ok: false, message: "كلمة المرور غير صحيحة." }, 401);
    }

    const { data: targetProf, error: tErr } = await adminClient
      .from("profiles")
      .select("id, email, full_name, role, linked_entity_id, is_active")
      .eq("id", accountId)
      .maybeSingle();

    if (tErr || !targetProf || !targetProf.is_active) {
      await recordFailure();
      return jsonResponse({ ok: false, message: "الحساب غير متاح أو معطّل من قِبل الإدارة." }, 401);
    }
    if (targetProf.role === "client") {
      return jsonResponse(
        { ok: false, client_portal_only: true, message: "حسابات العملاء تعمل عبر بوابة الويب والجوال فقط." },
        403
      );
    }
    if (targetProf.role !== "admin" && targetProf.role !== "team_member") {
      return jsonResponse({ ok: false, message: "دور هذا الحساب غير مدعوم في برنامج سطح المكتب." }, 403);
    }

    const authApiKey = (req.headers.get("apikey") ?? Deno.env.get("SUPABASE_ANON_KEY") ?? "").trim();
    if (!authApiKey) {
      return jsonResponse({ ok: false, message: "مفتاح الاتصال السحابي غير متوفر." }, 500);
    }

    const authResp = await fetch(`${supabaseUrl.replace(/\/+$/, "")}/auth/v1/token?grant_type=password`, {
      method: "POST",
      headers: {
        apikey: authApiKey,
        "Content-Type": "application/json",
      },
      body: JSON.stringify({
        email: targetProf.email,
        password,
      }),
    });

    if (!authResp.ok) {
      const failState = await recordFailure();
      if (failState.locked && failState.retryAfter > 0) {
        const waitMins = Math.max(1, Math.ceil(failState.retryAfter / 60));
        return jsonResponse(
          {
            ok: false,
            locked: true,
            retry_after_seconds: failState.retryAfter,
            message: `تم قفل الحساب مؤقتاً لحمايته بعد 5 محاولات خاطئة. يرجى المحاولة بعد ${waitMins} دقيقة.`,
          },
          429
        );
      }
      return jsonResponse({ ok: false, message: "كلمة المرور غير صحيحة." }, 401);
    }

    recordLocalFailure(accountId, ipHash, true);
    await adminClient.rpc("record_desktop_signin_attempt", {
      p_account_id: accountId,
      p_client_ip: ipHash,
      p_success: true,
    });

    const authData = (await authResp.json()) as {
      access_token?: string;
      refresh_token?: string;
      expires_in?: number;
    };
    if (!authData.access_token) {
      return jsonResponse({ ok: false, message: "تعذر إنشاء جلسة الدخول." }, 500);
    }

    return jsonResponse({
      ok: true,
      access_token: authData.access_token,
      refresh_token: authData.refresh_token ?? "",
      expires_in: authData.expires_in ?? 3600,
      user_id: targetProf.id,
      email: targetProf.email,
      full_name: targetProf.full_name,
      role: targetProf.role,
      linked_entity_id: targetProf.linked_entity_id ?? null,
    });
  }

  // One-time bootstrap ONLY when zero admins exist (Fail-Closed by default unless explicit dev override)
  if (action === "bootstrap_first_admin") {
    const expectedSecret = (Deno.env.get("AGENCY_BOOTSTRAP_SECRET") ?? "").trim();
    const allowUnprotected = (Deno.env.get("ALLOW_UNPROTECTED_BOOTSTRAP") ?? "").trim().toLowerCase() === "true";
    const providedSecret = (req.headers.get("x-bootstrap-secret") ?? "").trim();

    if (expectedSecret) {
      if (!(await constantTimeEquals(providedSecret, expectedSecret))) {
        return jsonResponse({ ok: false, message: "رمز التأسيس السري غير مطابق." }, 403);
      }
    } else if (!allowUnprotected) {
      return jsonResponse(
        {
          ok: false,
          needs_secret_config: true,
          message: "رمز التأسيس AGENCY_BOOTSTRAP_SECRET غير معيّن بعد في Supabase Secrets.",
        },
        403
      );
    }

    const { count, error: countErr } = await adminClient
      .from("profiles")
      .select("id", { count: "exact", head: true })
      .eq("role", "admin");

    if (countErr) {
      return jsonResponse({ ok: false, message: "تعذر التحقق من حالة المديرين." }, 500);
    }
    if ((count ?? 0) > 0) {
      return jsonResponse(
        { ok: false, message: "يوجد حساب مدير عام أساسي مسبقاً؛ لا يمكن إنشاء مدير جديد من شاشة التثبيت. سجّل الدخول بحسابك الموحّد." },
        403
      );
    }

    const email = normalizeCustomEmail(body.email, "admin");
    const password = String(body.password ?? "");
    const fullName = String(body.full_name ?? "المدير العام").trim();

    if (!email || !email.includes("@")) {
      return jsonResponse({ ok: false, message: "يرجى إدخال صيغة بريد صالحة للأدمن." }, 400);
    }
    if (password.length < 8 || password.length > 128) {
      return jsonResponse({ ok: false, message: "كلمة المرور الأدمن الأول يجب أن تكون بين 8 و 128 حرفاً." }, 400);
    }

    const { data: existingByEmail } = await adminClient
      .from("profiles")
      .select("id, email, role")
      .eq("email", email.toLowerCase())
      .maybeSingle();

    if (existingByEmail) {
      return jsonResponse(
        {
          ok: false,
          existing_user_id: existingByEmail.id,
          message: `هذا البريد (${email}) مسجّل مسبقاً بالبوابة السحابية (الدور الحالي: ${existingByEmail.role}). استخدم تحديث الحساب (update_profile) أو إعادة تعيين كلمة المرور (reset_password).`,
        },
        409
      );
    }

    const { data: created, error: createErr } = await adminClient.auth.admin.createUser({
      email,
      password,
      email_confirm: true,
      user_metadata: { full_name: fullName || "المدير العام" },
      app_metadata: { role: "admin" },
    });

    if (createErr || !created.user) {
      return jsonResponse({ ok: false, message: createErr?.message ?? "تعذر إنشاء حساب الأدمن." }, 400);
    }

    const { error: profErr } = await adminClient.from("profiles").insert({
      id: created.user.id,
      email,
      full_name: fullName || "المدير العام",
      role: "admin",
      linked_entity_id: null,
      is_active: true,
      must_change_password: false,
    });

    if (profErr) {
      await adminClient.auth.admin.deleteUser(created.user.id);
      return jsonResponse({ ok: false, message: "تعذر حفظ ملف الأدمن الأول." }, 500);
    }

    // حماية ضد سباق التأسيس المتزامن (TOCTOU)
    const { count: postCount } = await adminClient
      .from("profiles")
      .select("id", { count: "exact", head: true })
      .eq("role", "admin");
    if ((postCount ?? 0) > 1) {
      await adminClient.from("profiles").delete().eq("id", created.user.id);
      await adminClient.auth.admin.deleteUser(created.user.id);
      return jsonResponse({ ok: false, message: "تم تأسيس حساب أدمن مسبقاً بالتوازي." }, 409);
    }

    // إنشاء سجل المدير الأساسي الموحّد في team_members لعدم تكرار المعرّف عبر الأجهزة
    await adminClient.from("team_members").upsert({
      id: created.user.id,
      full_name: fullName || "المدير العام",
      username: "admin",
      role_type: 1,
      custom_role_key: "",
      custom_role_title: "",
      phone: "",
      email,
      monthly_rate_or_salary: 0,
      is_active: true,
    }, { onConflict: "id" });

    return jsonResponse(
      { ok: true, user_id: created.user.id, email, role: "admin", message: "تم تأسيس حساب المدير الأساسي وتفعيله بنجاح." },
      201
    );
  }

  // All management actions strictly verify authenticated active admin JWT
  const authHeader = req.headers.get("Authorization") ?? "";
  const token = authHeader.startsWith("Bearer ") ? authHeader.slice(7).trim() : "";
  if (!token) {
    return jsonResponse({ ok: false, message: "رمز الجلسة (Authorization) مفقود." }, 401);
  }

  const { data: userData, error: userErr } = await adminClient.auth.getUser(token);
  if (userErr || !userData.user) {
    return jsonResponse({ ok: false, message: "جلسة الدخول منتهية أو غير صالحة." }, 401);
  }

  const callerId = userData.user.id;
  const { data: callerProfile, error: callerErr } = await adminClient
    .from("profiles")
    .select("id, role, is_active, full_name")
    .eq("id", callerId)
    .single();

  if (callerErr || !callerProfile || callerProfile.role !== "admin" || !callerProfile.is_active) {
    return jsonResponse({ ok: false, message: "صلاحية المدير العام (admin) مطلوبة." }, 403);
  }

  if (action === "list_profiles") {
    const { data, error } = await adminClient
      .from("profiles")
      .select("id, email, full_name, role, linked_entity_id, is_active, must_change_password, created_at")
      .order("created_at", { ascending: false });

    if (error) return jsonResponse({ ok: false, message: error.message }, 500);
    return jsonResponse({ ok: true, profiles: data ?? [] });
  }

  if (action === "provision_user") {
    const role = String(body.role ?? "").trim();
    if (!["admin", "client", "team_member"].includes(role)) {
      return jsonResponse({ ok: false, message: "الدور المحدد غير صالح." }, 400);
    }

    const email = normalizeCustomEmail(body.email, role);
    const password = String(body.password ?? "");
    const fullName = String(body.full_name ?? "").trim();
    const rawLinkedId = body.linked_entity_id ? String(body.linked_entity_id).trim() : null;
    const linkedEntityId = role === "admin" ? null : rawLinkedId;
    const mustChangePassword = Boolean(body.must_change_password ?? false);

    if (!email || !email.includes("@")) {
      return jsonResponse({ ok: false, message: "صيغة البريد الإلكتروني غير صالحة." }, 400);
    }
    const minPwdLen = role === "admin" ? 8 : 6;
    if (password.length < minPwdLen || password.length > 128) {
      return jsonResponse({ ok: false, message: `كلمة المرور يجب أن تكون بين ${minPwdLen} و 128 حرفاً.` }, 400);
    }
    if (!fullName) {
      return jsonResponse({ ok: false, message: "الاسم الكامل مطلوب." }, 400);
    }
    if (role !== "admin" && (!linkedEntityId || !UUID_REGEX.test(linkedEntityId))) {
      return jsonResponse({ ok: false, message: "معرّف الكيان المرتبط (العميل أو عضو الفريق) غير صالح." }, 400);
    }

    const { data: existingByEmail } = await adminClient
      .from("profiles")
      .select("id, email, role")
      .eq("email", email.toLowerCase())
      .maybeSingle();

    if (existingByEmail) {
      return jsonResponse(
        {
          ok: false,
          existing_user_id: existingByEmail.id,
          message: `هذا البريد (${email}) مسجّل مسبقاً بالبوابة السحابية (الدور الحالي: ${existingByEmail.role}). استخدم تحديث الحساب (update_profile) أو إعادة تعيين كلمة المرور (reset_password).`,
        },
        409
      );
    }

    const { data: created, error: createErr } = await adminClient.auth.admin.createUser({
      email,
      password,
      email_confirm: true,
      user_metadata: { full_name: fullName },
      app_metadata: { role, linked_entity_id: linkedEntityId },
    });

    if (createErr || !created.user) {
      return jsonResponse({ ok: false, message: createErr?.message ?? "تعذر إنشاء الحساب في Auth." }, 400);
    }

    const { data: insertedProfile, error: profErr } = await adminClient
      .from("profiles")
      .insert({
        id: created.user.id,
        email,
        full_name: fullName,
        role,
        linked_entity_id: linkedEntityId,
        is_active: true,
        must_change_password: mustChangePassword,
      })
      .select()
      .single();

    if (profErr) {
      await adminClient.auth.admin.deleteUser(created.user.id);
      return jsonResponse({ ok: false, message: profErr.message }, 500);
    }

    // Automatically open direct support/work chat channel between Admin and the new account
    if (role === "client" || role === "team_member") {
      const roomType = role === "client" ? "client_admin" : "team_dm";
      const roomTitle = role === "client" ? `محادثة العميل: ${fullName}` : `مباشر: ${fullName}`;
      const { data: room } = await adminClient
        .from("chat_rooms")
        .insert({
          room_type: roomType,
          title: roomTitle,
          client_id: role === "client" ? linkedEntityId : null,
          created_by: callerId,
        })
        .select("id")
        .single();

      if (room?.id) {
        await adminClient.from("chat_room_members").insert([
          { room_id: room.id, user_id: callerId },
          { room_id: room.id, user_id: created.user.id },
        ]);
      }
    }

    return jsonResponse(
      { ok: true, profile: insertedProfile, email, message: "تم إنشاء الحساب وتفعيله فوراً بدون تأكيد بريد." },
      201
    );
  }

  if (action === "reset_password") {
    const targetUserId = String(body.target_user_id ?? "").trim();
    const newPassword = String(body.new_password ?? "");
    const mustChange = Boolean(body.must_change_password ?? true);

    if (!UUID_REGEX.test(targetUserId)) {
      return jsonResponse({ ok: false, message: "المعرّف الصالح مطلوب." }, 400);
    }

    const { data: existingProf, error: findErr } = await adminClient
      .from("profiles")
      .select("id, role")
      .eq("id", targetUserId)
      .single();
    if (findErr || !existingProf) {
      return jsonResponse({ ok: false, message: "تعذر العثور على الحساب المطلوب." }, 404);
    }

    const minPwdLen = existingProf.role === "admin" ? 8 : 6;
    if (newPassword.length < minPwdLen || newPassword.length > 128) {
      return jsonResponse({ ok: false, message: `كلمة المرور الجديدة يجب أن تكون بين ${minPwdLen} و 128 حرفاً.` }, 400);
    }

    const { error: updErr } = await adminClient.auth.admin.updateUserById(targetUserId, {
      password: newPassword,
    });
    if (updErr) {
      return jsonResponse({ ok: false, message: "تعذر تحديث كلمة المرور في خدمة المصادقة." }, 400);
    }

    const { error: profUpdErr } = await adminClient
      .from("profiles")
      .update({ must_change_password: mustChange, updated_at: new Date().toISOString() })
      .eq("id", targetUserId);
    if (profUpdErr) {
      return jsonResponse({ ok: false, message: "تم تغيير كلمة المرور لكن تعذر تحديث حالة الملف." }, 500);
    }

    return jsonResponse({ ok: true, message: "تم تحديث كلمة المرور بنجاح." });
  }

  if (action === "update_profile") {
    const targetUserId = String(body.target_user_id ?? "").trim();
    if (!UUID_REGEX.test(targetUserId)) {
      return jsonResponse({ ok: false, message: "معرّف الحساب المستهدف غير صالح." }, 400);
    }

    const { data: targetProfile, error: findErr } = await adminClient
      .from("profiles")
      .select("id, email, full_name, role, is_active, linked_entity_id")
      .eq("id", targetUserId)
      .single();

    if (findErr || !targetProfile) {
      return jsonResponse({ ok: false, message: "تعذر العثور على الحساب المطلوب." }, 404);
    }

    const nextRole = body.role ? String(body.role).trim() : targetProfile.role;
    if (!["admin", "client", "team_member"].includes(nextRole)) {
      return jsonResponse({ ok: false, message: "الدور المحدد غير صالح." }, 400);
    }
    const nextName = body.full_name ? String(body.full_name).trim() : targetProfile.full_name;
    const nextActive = typeof body.is_active === "boolean" ? body.is_active : targetProfile.is_active;
    const newPassword = body.new_password ? String(body.new_password) : "";

    if (targetProfile.role === "admin" && (nextRole !== "admin" || !nextActive)) {
      if (targetUserId === callerId) {
        return jsonResponse({ ok: false, message: "لا يمكن تخفيض أو تعطيل حسابك الإداري الحالي." }, 400);
      }
      const { count: activeAdmins } = await adminClient
        .from("profiles")
        .select("id", { count: "exact", head: true })
        .eq("role", "admin")
        .eq("is_active", true);
      if ((activeAdmins ?? 0) <= 1) {
        return jsonResponse({ ok: false, message: "لا يمكن تعطيل أو تخفيض آخر حساب مدير نشط." }, 400);
      }
    }

    const roleChanged = nextRole !== targetProfile.role;
    const requestedLinkedId = body.linked_entity_id && UUID_REGEX.test(String(body.linked_entity_id))
      ? String(body.linked_entity_id)
      : null;
    const nextLinkedId = nextRole === "admin"
      ? null
      : (roleChanged ? requestedLinkedId : (requestedLinkedId ?? targetProfile.linked_entity_id));

    const authUpdate: Record<string, unknown> = {
      user_metadata: { full_name: nextName },
      app_metadata: { role: nextRole, linked_entity_id: nextLinkedId },
      ban_duration: nextActive ? "none" : "876000h",
    };
    if (newPassword) {
      const minLen = nextRole === "admin" ? 8 : 6;
      if (newPassword.length < minLen || newPassword.length > 128) {
        return jsonResponse({ ok: false, message: `كلمة المرور يجب أن تكون بين ${minLen} و 128 حرفاً.` }, 400);
      }
      authUpdate.password = newPassword;
    }

    const { error: authErr } = await adminClient.auth.admin.updateUserById(targetUserId, authUpdate);
    if (authErr) {
      return jsonResponse({ ok: false, message: authErr.message || "تعذر تحديث بيانات المصادقة." }, 400);
    }

    const { error: profErr } = await adminClient
      .from("profiles")
      .update({
        full_name: nextName,
        role: nextRole,
        is_active: nextActive,
        linked_entity_id: nextLinkedId,
        updated_at: new Date().toISOString(),
      })
      .eq("id", targetUserId);

    if (profErr) {
      await adminClient.auth.admin.updateUserById(targetUserId, {
        user_metadata: { full_name: targetProfile.full_name },
        app_metadata: { role: targetProfile.role, linked_entity_id: targetProfile.linked_entity_id },
        ban_duration: targetProfile.is_active ? "none" : "876000h",
      });
      return jsonResponse({ ok: false, message: "فشل تحديث بيانات الملف وتم التراجع عن تغييرات المصادقة." }, 500);
    }

    return jsonResponse({ ok: true, message: `تم تحديث حساب «${nextName}» (${nextRole}) بنجاح.` });
  }

  if (action === "toggle_active") {
    const targetUserId = String(body.target_user_id ?? "").trim();
    const isActive = Boolean(body.is_active);
    if (!UUID_REGEX.test(targetUserId) || targetUserId === callerId) {
      return jsonResponse({ ok: false, message: "لا يمكن تعطيل حسابك الحالي أو معرّف غير صالح." }, 400);
    }

    const { data: targetProfile, error: targetErr } = await adminClient
      .from("profiles")
      .select("id, role, is_active")
      .eq("id", targetUserId)
      .single();

    if (targetErr || !targetProfile) {
      return jsonResponse({ ok: false, message: "تعذر العثور على الحساب المطلوب." }, 404);
    }

    if (!isActive && targetProfile.role === "admin") {
      const { count: activeAdminsCount, error: adminCntErr } = await adminClient
        .from("profiles")
        .select("id", { count: "exact", head: true })
        .eq("role", "admin")
        .eq("is_active", true);

      if (adminCntErr) {
        return jsonResponse({ ok: false, message: "تعذر التحقق من عدد المديرين النشطين." }, 500);
      }

      if ((activeAdminsCount ?? 0) <= 1) {
        return jsonResponse(
          { ok: false, message: "لا يمكن تعطيل آخر مدير نشط في المنظومة؛ يجب بقاء مدير نشط واحد على الأقل." },
          400
        );
      }
    }

    const { error: banErr } = await adminClient.auth.admin.updateUserById(targetUserId, {
      ban_duration: isActive ? "none" : "876000h",
    });
    if (banErr) {
      return jsonResponse({ ok: false, message: "تعذر تحديث حالة الحساب في خدمة المصادقة." }, 400);
    }

    const { error: dbUpdErr } = await adminClient
      .from("profiles")
      .update({ is_active: isActive, updated_at: new Date().toISOString() })
      .eq("id", targetUserId);
    if (dbUpdErr) {
      // تراجع فوري لمنع عدم تطابق حالة المصادقة مع جدول profiles
      await adminClient.auth.admin.updateUserById(targetUserId, {
        ban_duration: targetProfile.is_active ? "none" : "876000h",
      });
      return jsonResponse({ ok: false, message: "تعذر حفظ الحالة في قاعدة البيانات؛ تم التراجع تلقائياً." }, 500);
    }

    return jsonResponse({
      ok: true,
      is_active: isActive,
      message: isActive ? "تم إعادة تفعيل الحساب بنجاح." : "تم تجميد الحساب ومنع دخوله.",
    });
  }

  return jsonResponse({ ok: false, message: `Unsupported action: ${action}` }, 400);
});
