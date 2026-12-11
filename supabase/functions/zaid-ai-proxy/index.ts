import "jsr:@supabase/functions-js/edge-runtime.d.ts";
import { createClient } from "npm:@supabase/supabase-js@2";

const DEFAULT_ALLOWED_ORIGINS = [
  "https://vivid-pulsee.netlify.app",
  "http://localhost:5173",
  "http://127.0.0.1:5173",
];
const MAX_BODY_BYTES = 10_500_000;
const RATE_WINDOW_MS = 60_000;
const MAX_REQUESTS_PER_MINUTE = 30;
const userRateMap = new Map<string, { count: number; resetAt: number }>();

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
    "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type, x-region",
    "Access-Control-Allow-Methods": "POST, OPTIONS",
  };
}

function checkRateLimit(userId: string): boolean {
  const now = Date.now();
  if (userRateMap.size > 1000) {
    for (const [k, v] of userRateMap.entries()) {
      if (now >= v.resetAt) userRateMap.delete(k);
    }
  }
  const entry = userRateMap.get(userId);
  if (!entry || now >= entry.resetAt) {
    userRateMap.set(userId, { count: 1, resetAt: now + RATE_WINDOW_MS });
    return true;
  }
  if (entry.count >= MAX_REQUESTS_PER_MINUTE) return false;
  entry.count += 1;
  return true;
}

async function readBoundedText(req: Request, maxBytes: number): Promise<string> {
  if (!req.body) return "";
  const reader = req.body.getReader();
  const chunks: Uint8Array[] = [];
  let total = 0;
  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    total += value.byteLength;
    if (total > maxBytes) {
      await reader.cancel();
      throw new Error("BODY_TOO_LARGE");
    }
    chunks.push(value);
  }
  const merged = new Uint8Array(total);
  let offset = 0;
  for (const chunk of chunks) {
    merged.set(chunk, offset);
    offset += chunk.byteLength;
  }
  return new TextDecoder("utf-8").decode(merged);
}

interface ProviderSlot {
  provider: string;
  slotIndex: number;
  endpoint: string;
  apiKey: string;
  model: string;
  visionSupported: boolean;
  supportsTools: boolean;
}

function splitSecretKeys(raw: string | undefined): string[] {
  if (!raw) return [];
  return raw
    .split(/[\s,;]+/)
    .map((k) => k.trim())
    .filter((k) => k.length >= 8);
}

function redactSecrets(text: string, keys: string[]): string {
  let sanitized = text || "";
  for (const key of keys) {
    if (key && key.length >= 6) {
      sanitized = sanitized.split(key).join("[REDACTED_KEY]");
    }
  }
  return sanitized.slice(0, 400);
}

function countImagesInMessages(messages: unknown[]): number {
  let count = 0;
  for (const m of messages) {
    if (!m || typeof m !== "object") continue;
    const content = (m as Record<string, unknown>).content;
    if (!Array.isArray(content)) continue;
    for (const part of content) {
      if (part && typeof part === "object" && (part as Record<string, unknown>).type === "image_url") {
        count++;
      }
    }
  }
  return count;
}

function isSafePublicHttpsUrl(rawUrl: string): boolean {
  if (!rawUrl.startsWith("https://")) return false;
  try {
    const parsedUrl = new URL(rawUrl);
    if (parsedUrl.protocol !== "https:") return false;
    if (parsedUrl.port && parsedUrl.port !== "443") return false;
    if (parsedUrl.username || parsedUrl.password) return false;

    const h = parsedUrl.hostname.toLowerCase().replace(/^\[|\]$/g, "");
    if (!h) return false;
    if (/^\d+$/.test(h) || /^0x/i.test(h) || h.includes("::ffff:") || h.includes(":")) return false;

    const isPrivateOrLocal =
      h === "localhost" ||
      h.endsWith(".localhost") ||
      h.endsWith(".local") ||
      h.endsWith(".internal") ||
      h === "metadata.google.internal" ||
      /^(0\.|127\.|10\.|192\.168\.|169\.254\.|172\.(1[6-9]|2\d|3[01])\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.)/.test(h);

    if (isPrivateOrLocal) return false;
    return /^[a-z0-9.-]+\.[a-z]{2,}$/i.test(h);
  } catch {
    return false;
  }
}

function validateMessagePayloads(messages: unknown[]): string | null {
  if (!Array.isArray(messages) || messages.length === 0) {
    return "قائمة الرسائل مطلوبة.";
  }
  if (messages.length > 100) {
    return "تم تجاوز الحد الأقصى لطول المحادثة (100 رسالة).";
  }
  const allowedRoles = new Set(["system", "user", "assistant", "tool"]);
  const safeRasterDataUri = /^data:image\/(png|jpeg|jpg|webp|gif);base64,/i;
  let images = 0;
  for (const msg of messages) {
    if (!msg || typeof msg !== "object") return "صيغة رسالة غير صالحة.";
    const role = String((msg as Record<string, unknown>).role ?? "");
    if (!allowedRoles.has(role)) {
      return "دور رسالة غير مسموح به.";
    }
    const content = (msg as Record<string, unknown>).content;
    if (Array.isArray(content)) {
      for (const part of content) {
        if (!part || typeof part !== "object") continue;
        const partObj = part as Record<string, unknown>;
        if (partObj.type === "image_url") {
          images++;
          const imageUrlObj = partObj.image_url as Record<string, unknown> | undefined;
          const url = String(imageUrlObj?.url ?? "").trim();
          const isSafeData = safeRasterDataUri.test(url);
          const isSafeHttps = !isSafeData && isSafePublicHttpsUrl(url);
          if (!isSafeData && !isSafeHttps) {
            return "رابط أو نوع الصورة غير آمن أو غير مدعوم.";
          }
          if (url.length > 8_000_000) {
            return "حجم إحدى الصور كبير جداً بعد الترميز.";
          }
        }
      }
    }
  }
  if (images > 10) {
    return "الحد الأقصى للصور في الطلب الواحد هو 10 صور.";
  }
  return null;
}

function stripImagesForTextFallback(messages: unknown[]): unknown[] {
  return messages.map((m) => {
    if (!m || typeof m !== "object") return m;
    const obj = { ...(m as Record<string, unknown>) };
    if (!Array.isArray(obj.content)) return obj;
    const parts: string[] = [];
    for (const part of obj.content) {
      if (!part || typeof part !== "object") continue;
      const p = part as Record<string, unknown>;
      if (p.type === "text" && typeof p.text === "string") {
        parts.push(p.text);
      } else if (p.type === "image_url") {
        parts.push("[تم إرفاق صورة في الرسالة الأصلية]");
      }
    }
    obj.content = parts.join("\n");
    return obj;
  });
}

function buildProviderSlots(hasImages: boolean, startSlotHint: number): {
  slots: ProviderSlot[];
  summary: Array<{ provider: string; key_count: number; configured: boolean; model: string; vision: boolean }>;
} {
  const cerebrasKeys = splitSecretKeys(Deno.env.get("CEREBRAS_API_KEYS") ?? Deno.env.get("CEREBRAS_API_KEY"));
  const groqKeys = splitSecretKeys(Deno.env.get("GROQ_API_KEYS") ?? Deno.env.get("GROQ_API_KEY"));
  const zaiKeys = splitSecretKeys(Deno.env.get("ZAI_API_KEYS") ?? Deno.env.get("ZAI_API_KEY"));
  const cfAccount = (Deno.env.get("CF_ACCOUNT_ID") ?? "").trim();
  const cfToken = (Deno.env.get("CF_API_TOKEN") ?? "").trim();

  const cerebrasModel = (Deno.env.get("CEREBRAS_MODEL") ?? "qwen-3.8-27b").trim();
  const groqModel = hasImages
    ? (Deno.env.get("GROQ_VISION_MODEL") ?? "meta-llama/llama-4-scout-17b-16e-instruct").trim()
    : (Deno.env.get("GROQ_MODEL") ?? "llama-3.3-70b-versatile").trim();
  const zaiBase = (Deno.env.get("ZAI_BASE_URL") ?? "https://api.z.ai/api/paas/v4").replace(/\/+$/, "");
  const zaiModel = (Deno.env.get("ZAI_MODEL") ?? "glm-4.7-flash").trim();
  const cfModel = hasImages
    ? (Deno.env.get("CF_VISION_MODEL") ?? "@cf/meta/llama-3.2-11b-vision-instruct").trim()
    : (Deno.env.get("CF_MODEL") ?? "@cf/zai-org/glm-4.7-flash").trim();

  const cerebrasSlots: ProviderSlot[] = cerebrasKeys.map((apiKey, idx) => ({
    provider: "cerebras",
    slotIndex: idx,
    endpoint: "https://api.cerebras.ai/v1/chat/completions",
    apiKey,
    model: cerebrasModel,
    visionSupported: true,
    supportsTools: true,
  }));

  if (cerebrasSlots.length > 1 && startSlotHint > 0) {
    const offset = startSlotHint % cerebrasSlots.length;
    const head = cerebrasSlots.slice(offset);
    const tail = cerebrasSlots.slice(0, offset);
    cerebrasSlots.splice(0, cerebrasSlots.length, ...head, ...tail);
  }

  const groqSlots: ProviderSlot[] = groqKeys.map((apiKey, idx) => ({
    provider: "groq",
    slotIndex: idx,
    endpoint: "https://api.groq.com/openai/v1/chat/completions",
    apiKey,
    model: groqModel,
    visionSupported: true,
    supportsTools: true,
  }));

  const zaiSlots: ProviderSlot[] = zaiKeys.map((apiKey, idx) => ({
    provider: "zai",
    slotIndex: idx,
    endpoint: `${zaiBase}/chat/completions`,
    apiKey,
    model: zaiModel,
    visionSupported: false,
    supportsTools: true,
  }));

  const cfSlots: ProviderSlot[] =
    cfAccount && cfToken
      ? [
          {
            provider: "cloudflare",
            slotIndex: 0,
            endpoint: `https://api.cloudflare.com/client/v4/accounts/${cfAccount}/ai/v1/chat/completions`,
            apiKey: cfToken,
            model: cfModel,
            visionSupported: hasImages,
            supportsTools: !hasImages,
          },
        ]
      : [];

  const summary = [
    { provider: "cerebras", key_count: cerebrasKeys.length, configured: cerebrasKeys.length > 0, model: cerebrasModel, vision: cerebrasKeys.length > 0 },
    { provider: "groq", key_count: groqKeys.length, configured: groqKeys.length > 0, model: groqModel, vision: groqKeys.length > 0 },
    { provider: "zai", key_count: zaiKeys.length, configured: zaiKeys.length > 0, model: zaiModel, vision: false },
    { provider: "cloudflare", key_count: cfSlots.length, configured: cfSlots.length > 0, model: cfModel, vision: cfSlots.length > 0 },
  ];

  // Cerebras (qwen-3.8-27b) supports both native Vision and full Tool Calling; keep it primary with Groq/CF vision failover
  const orderedSlots = hasImages
    ? [...cerebrasSlots, ...groqSlots, ...cfSlots, ...zaiSlots]
    : [...cerebrasSlots, ...groqSlots, ...zaiSlots, ...cfSlots];

  return {
    slots: orderedSlots,
    summary,
  };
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

  try {
    const supabaseUrl = Deno.env.get("SUPABASE_URL") ?? "";
    const serviceRoleKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY") ?? "";
    if (!supabaseUrl || !serviceRoleKey) {
      return jsonResponse({ ok: false, message: "إعدادات الخادم السحابي ناقصة." }, 500);
    }

    const contentLengthHeader = Number(req.headers.get("content-length") ?? "0");
    if (Number.isFinite(contentLengthHeader) && contentLengthHeader > 10_500_000) {
      return jsonResponse({ ok: false, message: "حجم الطلب يتجاوز الحد الأقصى المسموح (10MB)." }, 413);
    }

    const authHeader = req.headers.get("Authorization") ?? "";
    const token = authHeader.startsWith("Bearer ") ? authHeader.slice(7).trim() : "";
    if (!token) {
      return jsonResponse({ ok: false, message: "رمز الجلسة (Authorization) مفقود." }, 401);
    }

    const adminClient = createClient(supabaseUrl, serviceRoleKey, {
      auth: { autoRefreshToken: false, persistSession: false },
    });

    const { data: userData, error: userErr } = await adminClient.auth.getUser(token);
    if (userErr || !userData.user) {
      return jsonResponse({ ok: false, message: "جلسة الدخول منتهية أو غير صالحة." }, 401);
    }

    const { data: callerProfile, error: callerErr } = await adminClient
      .from("profiles")
      .select("id, role, is_active")
      .eq("id", userData.user.id)
      .single();

    if (callerErr || !callerProfile || callerProfile.role !== "admin" || !callerProfile.is_active) {
      return jsonResponse({ ok: false, message: "المساعد زيد مخصص لصلاحية المدير العام (admin) فقط." }, 403);
    }

    if (!checkRateLimit(callerProfile.id)) {
      return jsonResponse({ ok: false, message: "تم تجاوز حد الطلبات المسموح به في الدقيقة؛ يرجى الانتظار قليلاً." }, 429);
    }

    let rawText: string;
    try {
      rawText = await readBoundedText(req, MAX_BODY_BYTES);
    } catch {
      return jsonResponse({ ok: false, message: "حجم بيانات JSON يتجاوز الحد الأقصى المسموح (10MB)." }, 413);
    }

    let body: Record<string, unknown>;
    try {
      body = JSON.parse(rawText);
    } catch {
      return jsonResponse({ ok: false, message: "بيانات JSON غير صالحة." }, 400);
    }

    const action = String(body.action ?? "chat");
    const rawSlotNum = Number(body.preferred_slot);
    const startSlotHint = Number.isFinite(rawSlotNum) && rawSlotNum > 0 ? Math.floor(rawSlotNum) : 0;
    const rawMessages = Array.isArray(body.messages) ? body.messages : [];
    const hasImages = countImagesInMessages(rawMessages) > 0;
    const { slots, summary } = buildProviderSlots(hasImages, startSlotHint);

    if (action === "health") {
      const visionConfigured = summary.some((p) => p.vision);
      return jsonResponse({
        ok: true,
        providers: summary,
        total_slots: slots.length,
        vision_configured: visionConfigured,
        needs_secret_config: slots.length === 0,
        message:
          slots.length > 0
            ? `جاهز مع ${slots.length} قنوات مفاتيح نشطة ومحمية داخل Supabase Secrets.`
            : "لم يتم تعيين أي مفاتيح ذكاء اصطناعي بعد في Supabase Secrets.",
      });
    }

    if (action !== "chat") {
      return jsonResponse({ ok: false, message: `Unsupported action: ${action}` }, 400);
    }

    const msgErr = validateMessagePayloads(rawMessages);
    if (msgErr) {
      return jsonResponse({ ok: false, message: msgErr }, 400);
    }

    if (slots.length === 0) {
      return jsonResponse(
        {
          ok: false,
          needs_secret_config: true,
          message: "يرجى إضافة CEREBRAS_API_KEYS (أو GROQ_API_KEYS / ZAI_API_KEYS) داخل Supabase Edge Function Secrets.",
        },
        503
      );
    }

    const cfAccountId = (Deno.env.get("CF_ACCOUNT_ID") ?? "").trim();
    const sensitiveTokens = [...slots.map((s) => s.apiKey), cfAccountId].filter((x) => x.length >= 6);
    const rawTemp = Number(body.temperature);
    const temperature = Number.isFinite(rawTemp) ? Math.min(1.2, Math.max(0, rawTemp)) : 0.2;
    const rawMaxTokens = Number(body.max_tokens);
    const maxTokens = Number.isFinite(rawMaxTokens) ? Math.min(8192, Math.max(128, Math.floor(rawMaxTokens))) : 4096;
    if (Array.isArray(body.tools) && body.tools.length > 64) {
      return jsonResponse({ ok: false, message: "تجاوز عدد الأدوات الحد الأقصى المسموح (64)." }, 400);
    }
    const tools = Array.isArray(body.tools) && body.tools.length > 0 ? body.tools : undefined;
    const attempts: Array<{ provider: string; slot_index: number; status: number; reason: string }> = [];

    const overallDeadlineMs = Date.now() + 52_000;

    for (let i = 0; i < slots.length; i++) {
      const remainingMs = overallDeadlineMs - Date.now();
      if (remainingMs < 3_000) {
        attempts.push({
          provider: "proxy",
          slot_index: i,
          status: 504,
          reason: "Overall proxy time budget exhausted before remaining slots.",
        });
        break;
      }

      const slot = slots[i];
      let usedTextFallback = hasImages && !slot.visionSupported;
      const effectiveMessages = usedTextFallback ? stripImagesForTextFallback(rawMessages) : rawMessages;

      const buildUpstreamBody = (msgsPayload: unknown[]): Record<string, unknown> => {
        const payload: Record<string, unknown> = {
          model: slot.model,
          messages: msgsPayload,
          temperature,
          max_tokens: maxTokens,
          stream: false,
        };
        if (tools && slot.supportsTools) {
          payload.tools = tools;
          payload.tool_choice = body.tool_choice ?? "auto";
        }
        return payload;
      };

      const perSlotTimeout = Math.min(26_000, Math.max(3_000, remainingMs));

      try {
        let resp = await fetch(slot.endpoint, {
          method: "POST",
          headers: {
            "Content-Type": "application/json",
            Authorization: `Bearer ${slot.apiKey}`,
          },
          body: JSON.stringify(buildUpstreamBody(effectiveMessages)),
          signal: AbortSignal.timeout(perSlotTimeout),
        });

        let respText = await resp.text();
        // Only if a vision-marked model explicitly rejects image_url with 400/422 AND no other vision slot remains, fall back gracefully to text
        const hasRemainingVisionSlot = slots.slice(i + 1).some((s) => s.visionSupported);
        if (!resp.ok && (resp.status === 400 || resp.status === 422) && hasImages && !usedTextFallback && !hasRemainingVisionSlot) {
          const lowerErr = respText.toLowerCase();
          if (lowerErr.includes("image") || lowerErr.includes("vision") || lowerErr.includes("multimodal") || lowerErr.includes("content")) {
            usedTextFallback = true;
            resp = await fetch(slot.endpoint, {
              method: "POST",
              headers: {
                "Content-Type": "application/json",
                Authorization: `Bearer ${slot.apiKey}`,
              },
              body: JSON.stringify(buildUpstreamBody(stripImagesForTextFallback(rawMessages))),
              signal: AbortSignal.timeout(Math.max(3_000, overallDeadlineMs - Date.now())),
            });
            respText = await resp.text();
          }
        }
        if (!resp.ok) {
          const cleanReason = redactSecrets(respText, sensitiveTokens);
          attempts.push({
            provider: slot.provider,
            slot_index: slot.slotIndex,
            status: resp.status,
            reason: cleanReason,
          });
          // Short-circuit client-side invalid request 400 when not tool-related
          if (resp.status === 400 && !tools) {
            return jsonResponse({ ok: false, message: "الطلب غير مقبول من مزود الذكاء الاصطناعي.", attempts }, 400);
          }
          continue;
        }

        const parsed = JSON.parse(respText);
        const choice = Array.isArray(parsed?.choices) ? parsed.choices[0] : null;
        if (!choice?.message) {
          attempts.push({
            provider: slot.provider,
            slot_index: slot.slotIndex,
            status: 502,
            reason: "Empty completion choice from provider",
          });
          continue;
        }

        return jsonResponse({
          ok: true,
          provider: slot.provider,
          model: slot.model,
          slot_index: slot.slotIndex,
          total_slots: slots.length,
          fallback_used: i > 0,
          vision_unavailable: hasImages && usedTextFallback,
          attempts_count: attempts.length + 1,
          choice,
          usage: parsed.usage ?? null,
        });
      } catch (err) {
        attempts.push({
          provider: slot.provider,
          slot_index: slot.slotIndex,
          status: 599,
          reason: redactSecrets(err instanceof Error ? err.message : String(err), sensitiveTokens),
        });
      }
    }

    return jsonResponse(
      {
        ok: false,
        message: "تعذر تنفيذ الطلب عبر جميع المفاتيح والمزودات المتاحة حالياً.",
        attempts,
        total_slots: slots.length,
      },
      502
    );
  } catch {
    return jsonResponse(
      {
        ok: false,
        message: "خطأ غير متوقع في الخادم السحابي.",
      },
      500
    );
  }
});
