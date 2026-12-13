import { defineConfig } from 'astro/config';
import sitemap from "@astrojs/sitemap";

// https://astro.build/config
export default defineConfig({
  site: 'https://moltenobsidian.dev',
  base: '/',
  output: 'static',
  // Keep small component scripts compatible with the site's script-src 'self' policy.
  vite: {
    build: { assetsInlineLimit: file => file.endsWith('.js') ? false : undefined },
  },
  integrations: [sitemap()]
});
