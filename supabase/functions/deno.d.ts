declare module "jsr:@supabase/functions-js/edge-runtime.d.ts" {}

declare module "npm:@supabase/supabase-js@2" {
  export function createClient(
    supabaseUrl: string,
    supabaseKey: string,
    options?: Record<string, unknown>,
  ): {
    auth: {
      getUser(jwt: string): Promise<{ data: { user: { id: string } | null }; error: unknown }>;
    };
    from(table: string): any;
  };
}

declare namespace Deno {
  export const env: {
    get(key: string): string | undefined;
  };
  export function serve(handler: (req: Request) => Response | Promise<Response>): void;
}
