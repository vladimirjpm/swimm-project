import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { resolve, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))

const swimmProjectPrefixRewrite = () => ({
  name: 'swimm-project-prefix-rewrite',
  configureServer(server) {
    server.middlewares.use((req, _res, next) => {
      const url = req.url;
      if (typeof url === 'string' && url.startsWith('/swimm-project/')) {
        req.url = url.replace('/swimm-project', '');
      }
      next();
    });
  },
});

// Dev-паритет к серверному rewrite (server/Swimm.API/Program.cs): чистые URL → html.
// Держать в синхроне с ним и с client/src/utils/routes.ts.
const cleanUrlRewrite = () => ({
  name: 'clean-url-rewrite',
  configureServer(server) {
    const resolve = (pathname) => {
      const seg = pathname.split('/').filter(Boolean);
      if (seg.length === 1) {
        return { results: '/results_main.html', competitions: '/competitions.html',
          groups: '/groups.html', clubs: '/results_main.html', 'my-media': '/media.html', 'my-favorites': '/my-favorites.html', reminders: '/reminders.html', 'setup-profile': '/setup-profile.html', about: '/about.html', privacy: '/help.html', terms: '/help.html',
          'season-best': '/season-best.html', h2h: '/h2h.html',
          records: '/records.html', normatives: '/normatives.html' }[seg[0]] ?? null;
      }
      if (seg.length >= 2) {
        if (seg[0] === 'records' && seg[1] === 'compare') return '/records-compare.html';
        if (seg[0] === 'competitions') return '/results_main.html';
        if (seg[0] === 'swimmers') return '/swimmer.html';
        if (seg[0] === 'clubs') return '/club.html';
        if (seg[0] === 'help') return '/help.html';
        if (seg[0] === 'groups') return seg[2] === 'results' ? '/results_main.html' : '/groups.html';
      }
      return null;
    };
    server.middlewares.use((req, _res, next) => {
      const url = req.url;
      if (typeof url === 'string') {
        const qIdx = url.indexOf('?');
        const pathname = qIdx === -1 ? url : url.slice(0, qIdx);
        const query = qIdx === -1 ? '' : url.slice(qIdx);
        // Только «чистые» пути без расширения в последнем сегменте.
        const lastSeg = pathname.slice(pathname.lastIndexOf('/') + 1);
        if (!lastSeg.includes('.') && !pathname.startsWith('/@') && !pathname.startsWith('/api') && !pathname.startsWith('/auth')) {
          const html = resolve(pathname);
          if (html) req.url = html + query;
        }
      }
      next();
    });
  },
});

// Переключатель тестового персонажа (docs/plans/test-personas-plan.md, этап 3): в dev вставляет
// плашку в КАЖДУЮ страницу, не трогая двенадцать точек входа. apply: 'serve' — в сборку не
// попадает вообще. Без dev-ручек API (/api/dev/personas) плашка просто не рисуется.
const devPersonaSwitcher = () => ({
  name: 'dev-persona-switcher',
  apply: 'serve',
  transformIndexHtml: () => [
    { tag: 'script', attrs: { type: 'module', src: '/src/dev/persona-switcher/mount.tsx' }, injectTo: 'body' },
  ],
});

export default defineConfig(({ command }) => ({
  // In dev we serve at '/', but we also accept '/swimm-project/*' via middleware.
  // Прод — ВСЕГДА '/': сборка раздаётся из wwwroot API с корня одного origin, и чистые URL
  // двухсегментные (/swimmers/{id}). При относительном base браузер попросил бы
  // /swimmers/swimmer.js и получил 404 — страница не грузилась бы вовсе. Прежнее './' было
  // ради GitHub Pages; тот деплой снесён в d3b25ab. Не откатывать (docs/plans/azure-deploy-plan.md Б2).
  base: '/',
  plugins: [react(), tailwindcss(), swimmProjectPrefixRewrite(), cleanUrlRewrite(), devPersonaSwitcher()],
  // Dev-прокси на API (Swimm.API, http://localhost:5078): относительные запросы клиента
  // (/api/*, /auth/*) уходят на бэкенд как same-origin — куки и antiforgery работают без CORS.
  // В проде клиент раздаётся самим API (wwwroot), поэтому те же относительные пути валидны.
  // SWIMM_API_TARGET позволяет указать другой инстанс API (например, второй на :5079),
  // не трогая конфиг — удобно, когда :5078 занят отладчиком Visual Studio.
  server: {
    proxy: {
      '/api': { target: process.env.SWIMM_API_TARGET ?? 'http://localhost:5078', changeOrigin: true },
      '/auth': { target: process.env.SWIMM_API_TARGET ?? 'http://localhost:5078', changeOrigin: true },
    },
  },
  build: {
    outDir: 'dist',
    rollupOptions: {
      input: {
        index: resolve(__dirname, 'index.html'),
        home: resolve(__dirname, 'home.html'),
        results_main: resolve(__dirname, 'results_main.html'),
        about: resolve(__dirname, 'about.html'),
        competitions: resolve(__dirname, 'competitions.html'),
        groups: resolve(__dirname, 'groups.html'),
        media: resolve(__dirname, 'media.html'),
        my_favorites: resolve(__dirname, 'my-favorites.html'),
        reminders: resolve(__dirname, 'reminders.html'),
        setup_profile: resolve(__dirname, 'setup-profile.html'),
        swimmer: resolve(__dirname, 'swimmer.html'),
        club: resolve(__dirname, 'club.html'),
        season_best: resolve(__dirname, 'season-best.html'),
        h2h: resolve(__dirname, 'h2h.html'),
        records: resolve(__dirname, 'records.html'),
        normatives: resolve(__dirname, 'normatives.html'),
        records_compare: resolve(__dirname, 'records-compare.html'),
        help: resolve(__dirname, 'help.html'),
      },
      output: {
        entryFileNames: '[name].js',
      },
    },
  },
}))
