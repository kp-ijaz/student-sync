// Service worker.
// Shows notifications sent to this device (Web Push), also while the app is closed, and caches only public static assets (styles, scripts, icons, offline page). API responses, pages with user data
// and files are never cached here. Notes saved for offline reading live in the signed-in user's localStorage and
// are cleared on sign-out.
const CACHE = "ss-static-v7";
const PRECACHE = ["/offline.html", "/js/offline.js", "/css/app.css", "/js/app.js", "/icons/favicon-32.png", "/icons/icon-192.png", "/manifest.webmanifest"];

self.addEventListener("install", (e) => {
  e.waitUntil(caches.open(CACHE).then((c) => c.addAll(PRECACHE)).then(() => self.skipWaiting()));
});

self.addEventListener("activate", (e) => {
  e.waitUntil(caches.keys().then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k)))).then(() => self.clients.claim()));
});

self.addEventListener("fetch", (e) => {
  const req = e.request;
  if (req.method !== "GET") return;
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;
  // Navigations: always go to the network; show the offline page only when the network is unavailable.
  if (req.mode === "navigate") {
    e.respondWith(fetch(req).catch(() => caches.match("/offline.html")));
    return;
  }
  // Static assets: stale-while-revalidate for our own css/js/icons/fonts only.
  if (/\.(css|js|svg|png|woff2?)$/.test(url.pathname) && !url.pathname.startsWith("/_blazor")) {
    e.respondWith(caches.open(CACHE).then(async (cache) => {
      const cached = await cache.match(req);
      const network = fetch(req).then((res) => { if (res.ok) cache.put(req, res.clone()); return res; }).catch(() => cached);
      return cached || network;
    }));
  }
});

// ---------- Notifications (Web Push) ----------
// The server sends { title, body, link, tag, unread }, readable only by this device. Every message is shown: browsers
// (iOS above all) end a subscription that receives messages without showing them.

// The app icon is part of the brand (Admin ▸ Branding), so it is read from the manifest, not fixed here.
let iconUrl = null;
const icon = async () => {
  if (iconUrl) return iconUrl;
  try {
    const manifest = await (await fetch("/manifest.webmanifest")).json();
    iconUrl = (manifest.icons && manifest.icons[0] && manifest.icons[0].src) || "/icons/icon-192.png";
  } catch { return "/icons/icon-192.png"; }
  return iconUrl;
};

// Only pages of this app are ever opened from a notification.
const target = (link) => {
  try {
    const url = new URL(link || "/notifications", self.location.origin);
    return url.origin === self.location.origin ? url.href : self.location.origin + "/notifications";
  } catch { return self.location.origin + "/notifications"; }
};

self.addEventListener("push", (e) => {
  let d = {};
  try { d = e.data ? e.data.json() : {}; } catch { d = {}; }
  e.waitUntil((async () => {
    await self.registration.showNotification(d.title || "New notification", {
      body: d.body || "",
      icon: await icon(),
      tag: d.tag || undefined,
      renotify: !!d.tag,
      data: { link: d.link || "/notifications" },
    });
    if (typeof d.unread === "number" && navigator.setAppBadge) await navigator.setAppBadge(d.unread).catch(() => {});
  })());
});

// A tap opens the page the notification is about: in the app's window when one is open, else in a new one.
self.addEventListener("notificationclick", (e) => {
  e.notification.close();
  const url = target(e.notification.data && e.notification.data.link);
  e.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    const open = windows.find((w) => new URL(w.url).origin === self.location.origin);
    if (open) {
      await open.focus().catch(() => {});
      if (open.url !== url && "navigate" in open) await open.navigate(url).catch(() => self.clients.openWindow(url));
      return;
    }
    await self.clients.openWindow(url);
  })());
});

// The browser replaced this device's subscription with a new one: save it for the signed-in person. The old address
// stops answering, and the server forgets it the next time it sends there. Nothing is subscribed from here: the event
// also follows "Turn off" and sign-out in some browsers, and only the page knows whether the person wants
// notifications (it subscribes again by itself the next time the app is opened, when they do).
self.addEventListener("pushsubscriptionchange", (e) => {
  const s = e.newSubscription;
  if (!s) return;
  const keys = s.toJSON().keys || {};
  e.waitUntil(fetch("/account/push", { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ endpoint: s.endpoint, p256dh: keys.p256dh, auth: keys.auth }) }).catch(() => {}));
});
