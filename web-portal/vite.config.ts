import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  build: {
    sourcemap: false,
    minify: 'esbuild',
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (id.includes('node_modules')) {
            if (id.includes('react-dom') || id.includes('\\react\\') || id.includes('/react/')) return 'vendor-react';
            if (id.includes('@supabase/supabase-js')) return 'vendor-supabase';
            if (id.includes('lucide-react')) return 'vendor-icons';
          }
          if (
            id.includes('ZaidAiWorkspace') ||
            id.includes('ZaidMarkdownView') ||
            id.includes('zaidEngine') ||
            id.includes('zaidTools')
          ) {
            return 'zaid-ai';
          }
          return undefined;
        },
      },
    },
  },
  server: {
    host: true,
    port: 5173,
    strictPort: true,
  },
  preview: {
    host: true,
    port: 5173,
    strictPort: true,
  },
});
