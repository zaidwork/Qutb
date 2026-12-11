import { createClient } from '@supabase/supabase-js';

const supabaseUrl = import.meta.env.VITE_SUPABASE_URL as string;
const supabaseAnonKey = import.meta.env.VITE_SUPABASE_ANON_KEY as string;

if (!supabaseUrl || !supabaseAnonKey) {
  throw new Error('Missing VITE_SUPABASE_URL or VITE_SUPABASE_ANON_KEY environment configuration.');
}

export const supabase = createClient(supabaseUrl, supabaseAnonKey, {
  auth: {
    persistSession: true,
    autoRefreshToken: true,
    detectSessionInUrl: false,
  },
});

export async function invokeAdminManageUsers<T = Record<string, unknown>>(
  body: Record<string, unknown>
): Promise<{ ok: boolean; message?: string } & T> {
  const { data: sessionData } = await supabase.auth.getSession();
  const token = sessionData.session?.access_token;
  if (!token) {
    return { ok: false, message: 'الجلسة غير نشطة، يرجى تسجيل الدخول أولاً.' } as { ok: boolean; message?: string } & T;
  }

  const res = await fetch(`${supabaseUrl}/functions/v1/admin-manage-users`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      apikey: supabaseAnonKey,
      Authorization: `Bearer ${token}`,
      'x-region': 'ap-northeast-1',
    },
    body: JSON.stringify(body),
  });

  const json = await res.json();
  return json as { ok: boolean; message?: string } & T;
}

export async function invokeZaidAiProxy<T = Record<string, unknown>>(
  body: Record<string, unknown>,
  signal?: AbortSignal
): Promise<{ ok: boolean; message?: string; needs_secret_config?: boolean } & T> {
  const { data: sessionData } = await supabase.auth.getSession();
  const token = sessionData.session?.access_token;
  if (!token) {
    return { ok: false, message: 'الجلسة غير نشطة، يرجى تسجيل الدخول أولاً.' } as {
      ok: boolean;
      message?: string;
      needs_secret_config?: boolean;
    } & T;
  }

  const res = await fetch(`${supabaseUrl}/functions/v1/zaid-ai-proxy`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      apikey: supabaseAnonKey,
      Authorization: `Bearer ${token}`,
      'x-region': 'ap-northeast-1',
    },
    body: JSON.stringify(body),
    signal,
  });

  const text = await res.text();
  try {
    return JSON.parse(text) as { ok: boolean; message?: string; needs_secret_config?: boolean } & T;
  } catch {
    return {
      ok: false,
      message: text || `HTTP ${res.status}`,
    } as { ok: boolean; message?: string; needs_secret_config?: boolean } & T;
  }
}
