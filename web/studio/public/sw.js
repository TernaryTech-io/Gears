// Gears Studio's service worker: what makes it installable, and the page it shows when a page is
// opened without a connection. It caches nothing else: everything comes from the server as before
// (the built files have hashed names, and the API is never cached), so a new deploy is there at the
// next load with nothing to update. While open, the Studio itself says when the connection drops.
const cache = 'gears-offline-v1'
const offline = ['/offline.html', '/gears-logo.png']

self.addEventListener('install', event => {
  event.waitUntil(caches.open(cache).then(c => c.addAll(offline)).then(() => self.skipWaiting()))
})

self.addEventListener('activate', event => {
  event.waitUntil(caches.keys()
    .then(keys => Promise.all(keys.filter(k => k.startsWith('gears-offline-') && k !== cache).map(k => caches.delete(k))))
    .then(() => self.clients.claim()))
})

// Only a page being opened: from the server, or the offline page when it can't be reached.
self.addEventListener('fetch', event => {
  if (event.request.mode !== 'navigate') return
  event.respondWith(fetch(event.request).catch(() => caches.match('/offline.html')))
})
