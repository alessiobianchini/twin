// Caches the app shell only. Calls to /api are never intercepted: nothing personal is stored here.
const SHELL = 'twin-shell-v4';
const FILES = ['/', '/index.html', '/style.css', '/app.js', '/icon.svg', '/icon-192.png', '/icon-512.png', '/manifest.webmanifest', '/i18n/en.json', '/i18n/it.json', '/i18n/es.json', '/i18n/fr.json', '/i18n/de.json'];

self.addEventListener('install', (event) => {
  event.waitUntil(caches.open(SHELL).then((cache) => cache.addAll(FILES)));
  self.skipWaiting();
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys().then((keys) => Promise.all(keys.filter((k) => k !== SHELL).map((k) => caches.delete(k)))).then(() => self.clients.claim())
  );
});

self.addEventListener('fetch', (event) => {
  const url = new URL(event.request.url);
  if (event.request.method !== 'GET' || url.origin !== location.origin || url.pathname.startsWith('/api')) return;
  // Network first so an update is picked up; the cache only covers being offline.
  event.respondWith(fetch(event.request).catch(() => caches.match(event.request)));
});
