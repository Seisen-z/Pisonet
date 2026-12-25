import { defineConfig, loadEnv } from "vite";
import react from "@vitejs/plugin-react";

// Added to production builds only, because the dev server needs inline scripts.
// Only this shop's Supabase project may be contacted.
function contentSecurityPolicy(supabaseUrl) {
  const api = supabaseUrl ? ` ${new URL(supabaseUrl).origin}` : "";
  const content = [
    "default-src 'none'",
    "script-src 'self'",
    "style-src 'self' 'unsafe-inline'",
    "img-src 'self' data:",
    "font-src 'self'",
    `connect-src 'self'${api}`,
    "base-uri 'none'",
    "form-action 'self'",
  ].join("; ");
  return {
    name: "content-security-policy",
    apply: "build",
    transformIndexHtml: () => [
      {
        tag: "meta",
        attrs: { "http-equiv": "Content-Security-Policy", content },
        injectTo: "head-prepend",
      },
    ],
  };
}

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), "VITE_");
  return { plugins: [react(), contentSecurityPolicy(env.VITE_SUPABASE_URL)] };
});
