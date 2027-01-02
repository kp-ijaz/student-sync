// Browser helpers (no user data is stored here except notes the user explicitly saves for offline use).
window.ss = {
  openUrl: (url) => { window.open(url, "_blank", "noopener"); },
  download: (filename, content, type) => {
    const blob = new Blob([content], { type: type || "text/plain" });
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob); a.download = filename; a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 1000);
  },
  setLang: (lang) => { document.cookie = `ss_lang=${lang}; path=/; max-age=31536000; samesite=lax`; },
  // Offline notes: only notes a teacher marked "available offline" and the student chose to save.
  saveOfflineNote: (userId, id, title, html) => {
    const key = `ss-offline-${userId}`;
    const notes = JSON.parse(localStorage.getItem(key) || "{}");
    notes[id] = { title, html, savedAt: new Date().toISOString() };
    localStorage.setItem(key, JSON.stringify(notes));
    localStorage.setItem("ss-offline-owner", userId);
  },
  clearOffline: () => {
    Object.keys(localStorage).filter(k => k.startsWith("ss-offline")).forEach(k => localStorage.removeItem(k));
  },
  currentTime: (el) => (el && el.currentTime) || 0,
  renderMath: (el) => {
    if (!el || !window.renderMathInElement) return;
    window.renderMathInElement(el, { delimiters: [{ left: "\\(", right: "\\)", display: false }, { left: "\\[", right: "\\]", display: true }, { left: "$$", right: "$$", display: true }], throwOnError: false });
  },
  scrollToBottom: (el) => { if (el) el.scrollTop = el.scrollHeight; },
  // Sideways chip rows (phones): bring the chosen chip into view without scrolling the page.
  chipIntoView: (selector) => {
    const row = document.querySelector(selector);
    const chip = row && row.querySelector('[aria-pressed="true"]');
    if (!chip || row.scrollWidth <= row.clientWidth) return;
    row.scrollLeft = chip.offsetLeft - row.offsetLeft - (row.clientWidth - chip.offsetWidth) / 2;
  },
  // Deep links such as /sessions/{id}?tab=notes scroll to that section of the class page once it has loaded.
  scrollToId: (id) => {
    const el = document.getElementById(id);
    if (!el) return false;
    const reduce = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    el.scrollIntoView({ behavior: reduce ? "auto" : "smooth", block: "start" });
    return true;
  },
};

(function () {
  const banner = () => document.getElementById("offline-banner");
  const update = () => { const b = banner(); if (b) b.hidden = navigator.onLine; };
  window.addEventListener("online", update);
  window.addEventListener("offline", update);
  document.addEventListener("DOMContentLoaded", update);
  // Sign-out clears any notes saved for offline reading on this device.
  document.addEventListener("submit", (e) => { if (e.target && e.target.action && e.target.action.endsWith("/account/logout")) window.ss.clearOffline(); });
  if ("serviceWorker" in navigator) {
    window.addEventListener("load", () => navigator.serviceWorker.register("/service-worker.js").catch(() => {}));
  }
})();

// Install banner (InstallBanner.razor). Chromium browsers fire "beforeinstallprompt" when the app can be installed:
// keep the event and offer an Install button. iOS has no such event, so the banner shows the Share-menu steps there.
// Nothing is shown inside the installed app, or for 14 days after "Not now".
(function () {
  const KEY = "ss-install-dismissed", SNOOZE_MS = 14 * 24 * 60 * 60 * 1000;
  let deferred = null;
  const installed = () => window.matchMedia("(display-mode: standalone)").matches || window.navigator.standalone === true;
  // iPadOS reports itself as a Mac; the touch points tell them apart.
  const ios = /iPad|iPhone|iPod/.test(navigator.userAgent) || (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
  const snoozed = () => { try { return Date.now() - Number(localStorage.getItem(KEY) || 0) < SNOOZE_MS; } catch { return false; } };
  const mode = () => (installed() || snoozed() ? null : deferred ? "prompt" : ios ? "ios" : null);
  const update = () => {
    const m = mode();
    document.querySelectorAll("ss-install-banner").forEach((banner) => {
      banner.hidden = !m;
      banner.querySelectorAll("[data-install-mode]").forEach((el) => { el.hidden = el.dataset.installMode !== m; });
    });
  };
  window.addEventListener("beforeinstallprompt", (e) => { e.preventDefault(); deferred = e; update(); });
  window.addEventListener("appinstalled", () => { deferred = null; update(); });
  document.addEventListener("click", (e) => {
    const button = e.target instanceof Element ? e.target.closest("[data-install-action]") : null;
    if (!button) return;
    if (button.dataset.installAction === "dismiss") {
      try { localStorage.setItem(KEY, String(Date.now())); } catch { /* private mode: hidden for this page only */ }
      deferred = null;
    } else if (deferred) {
      const prompt = deferred;
      deferred = null; // a prompt event can be used once; the browser sends a new one if the person declines
      prompt.prompt();
    }
    update();
  });
  // Times follow the device (owner request 2026-12-29): a student from Kerala on holiday in the UAE sees UAE time
  // without setting anything. The layout renders the zone this session shows (data-zone) and the one stored on the
  // account (data-account). When the device's zone differs from either, the server is told: this session then shows the
  // device's zone (the page is drawn again only if what is on screen changes) and the account takes it for the wording
  // of notifications. Each device keeps its own zone on screen, so two devices on one account never fight over it.
  // A browser that hides its zone (it reports UTC) is ignored, and a zone the server refuses is not sent twice.
  customElements.define("ss-zone", class extends HTMLElement {
    connectedCallback() { this.check(); }
    static get observedAttributes() { return ["data-zone", "data-account"]; }
    attributeChangedCallback() { if (this.isConnected) this.check(); }
    async check() {
      const shown = this.dataset.zone, account = this.dataset.account || shown;
      let here = "";
      try { here = Intl.DateTimeFormat().resolvedOptions().timeZone || ""; } catch { /* very old browser: keep the account's zone */ }
      if (!shown || !here || here === "UTC" || here.startsWith("Etc/") || (here === shown && here === account)) return;
      let refused = null;
      try { refused = sessionStorage.getItem("ss-zone-refused"); } catch { /* private mode */ }
      if (refused === here || this.busy || this.sent === here) return;
      this.busy = true;
      try {
        const res = await fetch("/account/time-zone", { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ timeZoneId: here }) });
        if (res.ok) {
          this.sent = here; // once per page: the attributes of this page keep their old values
          if ((await res.json()).reload) location.reload();
        } else if (res.status >= 400 && res.status < 500 && res.status !== 401) {
          try { sessionStorage.setItem("ss-zone-refused", here); } catch { /* private mode */ }
        }
      } catch { /* offline: tried again on the next page */ }
      finally { this.busy = false; }
    }
  });

  customElements.define("ss-install-banner", class extends HTMLElement {
    connectedCallback() { update(); queueMicrotask(update); requestAnimationFrame(update); }
  });
  // Enhanced navigation re-applies the server markup (hidden); restore the state afterwards.
  if (window.Blazor && window.Blazor.addEventListener) window.Blazor.addEventListener("enhancedload", update);
})();

// Notifications on this device (PushDevice.razor), with the open Web Push standard: Android, iPhone/iPad (installed
// to the Home Screen, iOS 16.4+) and desktop browsers. The browser gives this device a subscription (an address at its
// own push service plus two keys); the server keeps it for the signed-in person and sends there. Rules:
//  - the question is the device's own ("Allow notifications?"), asked in answer to a tap: the first tap anywhere in
//    the app after signing in, and again on "Turn on". Browsers refuse a question that answers no tap (iPhone, Firefox),
//    and one that was closed is not repeated for a week (browsers block a site that keeps asking);
//  - whatever the answer, the person is told what happened and what to do next: nothing is ever silent;
//  - once allowed, the device follows whoever is signed in: it is saved again after every sign-in and removed on
//    sign-out, so nobody receives the previous person's notifications;
//  - "Turn off" on Profile is remembered on this device until the person turns it on again.
(function () {
  const OFF = "ss-push-off", SAVED = "ss-push-saved", SNOOZE = "ss-push-dismissed", SNOOZE_MS = 14 * 24 * 60 * 60 * 1000;
  const ASKED = "ss-push-asked", ASK_AGAIN_MS = 7 * 24 * 60 * 60 * 1000, WORKER_WAIT_MS = 10000;
  const supported = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
  const installed = () => window.matchMedia("(display-mode: standalone)").matches || window.navigator.standalone === true;
  const ios = /iPad|iPhone|iPod/.test(navigator.userAgent) || (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
  const get = (k) => { try { return localStorage.getItem(k); } catch { return null; } };
  const set = (k, v) => { try { v === null ? localStorage.removeItem(k) : localStorage.setItem(k, v); } catch { /* private mode */ } };
  let sub = null, busy = false, note = "", synced = null, syncedFor = null, fromStrip = false;

  // The server's public key and the signed-in person, from the element the page rendered.
  // (Blazor sets the attributes one by one: nothing is known until both are there.)
  const conf = () => {
    const el = [...document.querySelectorAll("ss-push[data-key][data-user]")].find((e) => e.dataset.key && e.dataset.user);
    return el ? { key: el.dataset.key, user: el.dataset.user } : null;
  };
  const permission = () => (supported ? Notification.permission : "denied");
  const mode = () => {
    if (!supported) return ios && !installed() ? "ios" : "unsupported";
    if (!conf()) return "unavailable";
    if (permission() === "denied") return "blocked";
    return sub ? "on" : "off";
  };
  const snoozed = () => Date.now() - Number(get(SNOOZE) || 0) < SNOOZE_MS;
  const update = () => {
    const m = mode();
    // One strip at a time: the offer to install the app comes first.
    const installOffer = !!document.querySelector("ss-install-banner:not([hidden])");
    document.querySelectorAll("ss-push").forEach((el) => {
      // The strip offers to turn notifications on, or says why this device cannot have them yet and what to do.
      const offer = m === "off" ? permission() === "default" : m === "blocked" || m === "ios" || m === "unsupported";
      // A line about what a press on the strip just did keeps the strip open, whatever the page has redrawn meanwhile.
      if (el.dataset.variant === "banner") el.hidden = !(offer && !snoozed() && !installOffer) && !(note && fromStrip);
      const where = installed() ? "app" : "browser";
      el.querySelectorAll("[data-push-mode]").forEach((c) => { c.hidden = !c.dataset.pushMode.split(" ").includes(m) || (!!c.dataset.pushIn && c.dataset.pushIn !== where); });
      // On the strip a line about what just happened takes the place of the general description: a phone has no room for both.
      if (el.dataset.variant === "banner" && note) el.querySelectorAll("span[data-push-mode]").forEach((c) => { c.hidden = true; });
      el.querySelectorAll("[data-push-note]").forEach((c) => { if (c.textContent !== note) c.textContent = note; c.hidden = !note; });
      el.querySelectorAll("[data-push-action]").forEach((b) => { b.disabled = busy; });
    });
  };

  const bytes = (b64url) => {
    const s = atob(b64url.replace(/-/g, "+").replace(/_/g, "/"));
    return Uint8Array.from(s, (c) => c.charCodeAt(0));
  };
  // A subscription made with another server key (the key pair was replaced) no longer works: make a new one.
  const sameKey = (s, key) => {
    const have = s.options && s.options.applicationServerKey;
    if (!have) return true;
    const a = new Uint8Array(have), b = bytes(key);
    return a.length === b.length && a.every((v, i) => v === b[i]);
  };
  const post = (path, body) => fetch(path, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body || {}) });
  const save = async (s, user) => {
    const keys = s.toJSON().keys || {};
    const res = await post("/account/push", { endpoint: s.endpoint, p256dh: keys.p256dh, auth: keys.auth });
    if (!res.ok) throw new Error("save " + res.status);
    set(SAVED, user + "|" + s.endpoint);
  };
  // One at a time: two subscriptions made at once could leave the server holding one the browser has dropped.
  let queue = Promise.resolve();
  const subscribe = () => (queue = queue.catch(() => {}).then(subscribeNow));
  // The service worker is registered when a page finishes loading; a tap can come before that, or the registration
  // can have failed. Register it here if it is missing, and never wait for it without end.
  const worker = async () => {
    if (!(await navigator.serviceWorker.getRegistration())) await navigator.serviceWorker.register("/service-worker.js");
    return Promise.race([navigator.serviceWorker.ready, new Promise((_, no) => setTimeout(() => no(new Error("worker")), WORKER_WAIT_MS))]);
  };
  const subscribeNow = async () => {
    const c = conf();
    const reg = await worker();
    let s = await reg.pushManager.getSubscription();
    if (s && !sameKey(s, c.key)) { await s.unsubscribe(); s = null; }
    if (!s) s = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: bytes(c.key) });
    await save(s, c.user);
    sub = s;
  };

  // Once per page: read this device's state, and keep an allowed device saved for whoever is signed in now.
  // (The page holds this element twice on Profile, and Blazor renders it twice: still one read and one save.)
  const sync = () => {
    const c = conf();
    // While Blazor is still filling the element there is no key yet: wait for it, and never start twice for one person.
    if (!c) { update(); return synced || Promise.resolve(); }
    const who = c.key + "|" + c.user;
    if (syncedFor !== who) { syncedFor = who; synced = read(c).catch(() => {}).then(update); }
    return synced;
  };
  const read = async (c) => {
    if (!supported || !c) return;
    const reg = await worker();
    sub = await reg.pushManager.getSubscription();
    if (permission() !== "granted" || get(OFF) === "1") return;
    if (sub && sameKey(sub, c.key) && get(SAVED) === c.user + "|" + sub.endpoint) return;
    try { await subscribe(); } catch { sub = await reg.pushManager.getSubscription().catch(() => null); /* tried again on the next page */ }
  };

  // What to do when the device said no, or showed no question at all.
  // An installed app has no address bar: there the phone's own Settings are the only place.
  const HOW = installed()
    ? "Open the phone's Settings, then Notifications, find this app and allow notifications. Then open the app again."
    : "Tap the lock or settings icon beside the address, choose Notifications, then Allow. On a phone, also allow notifications for the browser in the phone's Settings.";
  // Shows a line under the buttons for a while: a confirmation briefly, an instruction long enough to read and follow.
  const say = (text) => {
    note = text; update();
    if (text) setTimeout(() => { if (note === text) { note = ""; update(); } }, text.length > 80 ? 20000 : 8000);
  };
  const WAITING = "Your device is asking whether to allow notifications: choose Allow. If you see no question, tap the bell or lock icon beside the address.";
  // Asks the device's own question and acts on the answer. quiet: asked by the app on the first tap, not by a button.
  let asking = false;
  const enable = async (quiet) => {
    // The question is already open (or the browser tucked it beside the address): say where to look.
    if (asking) { if (!quiet) say(WAITING); return; }
    asking = true; askedHere = true;
    set(ASKED, String(Date.now()));
    // Asked here, at once, inside the tap: browsers (iOS above all) refuse a permission question that does not answer one.
    // The older form of the call (Safari before 15) answers through a function, not a promise: both are heard.
    const asked = new Promise((yes) => {
      try { const p = Notification.requestPermission(yes); if (p && p.then) p.then(yes, () => yes("default")); }
      catch { yes(permission()); }
    });
    if (!quiet) { note = ""; update(); }
    // Some browsers show the question as a small icon beside the address instead of a popup, and wait there for as
    // long as it takes. A tap on "Turn on" must never seem to do nothing: after a moment, say where the question is.
    const slow = quiet ? 0 : setTimeout(() => say(WAITING), 3000);
    const answer = await asked;
    clearTimeout(slow);
    // Said at once: with the answer given the strip has nothing left to offer and would close before the result is told.
    asking = false; busy = true; note = quiet || answer !== "granted" ? "" : "Turning notifications on…"; update();
    let said = "";
    try {
      // The first read of this device may still be running; it is not waited for without end.
      await Promise.race([synced || Promise.resolve(), new Promise((go) => setTimeout(go, WORKER_WAIT_MS))]);
      if (answer === "granted") {
        set(OFF, null);
        try { await subscribe(); said = "Notifications are on for this device."; }
        catch { said = "Notifications could not be turned on. Check your connection and try again."; }
      }
      // Said no, here or earlier: the strip and Profile now say how to allow them. Asked by the app itself on the
      // first tap (quiet), a closed question needs no remark; after "Turn on" it does, or the tap seems to do nothing.
      else if (answer === "denied") said = quiet ? "" : "Notifications are blocked for this app. " + HOW;
      else if (!quiet) said = "Your device did not ask, or the question was closed. " + HOW;
    } catch { said = quiet ? "" : "Something went wrong. Try again."; }
    busy = false; say(said);
  };
  const act = async (action, quiet) => {
    if (action === "dismiss") { set(SNOOZE, String(Date.now())); note = ""; update(); return; }
    if (busy) return;
    if (action === "enable") return enable(quiet);
    busy = true; note = ""; update();
    try {
      // The first read of this device may still be running; it is not waited for without end.
      await Promise.race([synced || Promise.resolve(), new Promise((go) => setTimeout(go, WORKER_WAIT_MS))]);
      if (action === "disable") {
        set(OFF, "1");
        if (sub) {
          const s = sub;
          sub = null; set(SAVED, null);
          await post("/account/push/off", { endpoint: s.endpoint }).catch(() => {});
          await s.unsubscribe().catch(() => {});
        }
      } else if (action === "test") {
        const res = await post("/account/push/test");
        const sent = res.ok ? (await res.json()).devices : -1;
        if (sent > 0) note = "Sent. It should arrive in a moment.";
        else if (sent < 0) note = "The test could not be sent. Try again in a moment.";
        else {
          // The push service no longer knows this device (the server has forgotten it too): subscribe it afresh.
          try {
            set(SAVED, null);
            if (sub) { await sub.unsubscribe().catch(() => {}); sub = null; }
            await subscribe();
            note = "This device had stopped receiving notifications. It is set up again: send another test.";
          } catch { note = "This device is no longer receiving notifications. Turn them off and on again."; }
        }
      }
    } catch { note = "Something went wrong. Try again."; }
    busy = false; say(note);
  };

  // The device's own question on the first tap in the app: no strip to find first. Only where it can be asked (not
  // yet answered, not turned off here, not closed within the last week) and never on a tap that leaves the page.
  // (Where nothing can be stored, as in private browsing, it is still asked only once on a page.)
  let askedHere = false;
  const mayAsk = () => !askedHere && supported && !!conf() && permission() === "default" && get(OFF) !== "1" && Date.now() - Number(get(ASKED) || 0) > ASK_AGAIN_MS;
  document.addEventListener("click", (e) => {
    const t = e.target instanceof Element ? e.target : null;
    if (!t || !e.isTrusted || t.closest("ss-push, form, a[target], a[download], input[type=file], label") || !mayAsk()) return;
    act("enable", true);
  }, true);

  document.addEventListener("click", (e) => {
    const button = e.target instanceof Element ? e.target.closest("ss-push [data-push-action]") : null;
    if (button) { fromStrip = !!button.closest('ss-push[data-variant="banner"]') && button.dataset.pushAction !== "dismiss"; act(button.dataset.pushAction); }
    // The install strip may have just been closed, which makes room for this one.
    else if (e.target instanceof Element && e.target.closest("[data-install-action]")) setTimeout(update, 0);
  });
  // Sign-out: tell the server which device this is (it stops sending here) and drop the subscription.
  document.addEventListener("submit", (e) => {
    const form = e.target;
    if (!sub || !form || !form.action || !form.action.endsWith("/account/logout")) return;
    const input = document.createElement("input");
    input.type = "hidden"; input.name = "pushEndpoint"; input.value = sub.endpoint;
    form.appendChild(input);
    set(SAVED, null);
    sub.unsubscribe().catch(() => {});
  });
  window.addEventListener("beforeinstallprompt", () => setTimeout(update, 0));
  window.addEventListener("appinstalled", () => setTimeout(update, 0));
  customElements.define("ss-push", class extends HTMLElement {
    // Blazor attaches the element first and fills it afterwards (and again when the page becomes interactive), so the
    // state is applied whenever its content arrives, not only now.
    connectedCallback() {
      update();
      this.filled = new MutationObserver(update);
      this.filled.observe(this, { childList: true, subtree: true });
      sync();
    }
    disconnectedCallback() { if (this.filled) this.filled.disconnect(); }
    // The key arrives with the interactive render when the first one could not read it.
    static get observedAttributes() { return ["data-key", "data-user"]; }
    attributeChangedCallback() { if (this.isConnected) { sync(); update(); } }
  });
  if (window.Blazor && window.Blazor.addEventListener) window.Blazor.addEventListener("enhancedload", update);

  // The number on the installed app's icon (where the device supports it) follows the unread notifications.
  window.ss.badge = (count) => {
    if (!navigator.setAppBadge) return;
    (count > 0 ? navigator.setAppBadge(count) : navigator.clearAppBadge()).catch(() => {});
  };
})();

// File inputs (FilePicker.razor). On a phone the file picker puts the browser in the background and the live connection
// often drops, so the server never hears which file was chosen. The server counts each choice it receives in
// data-file-seen; a choice still not counted a moment after the connection is back is sent again. It is sent again only
// after a reconnect, never while an upload may be running.
(function () {
  document.addEventListener("change", (e) => {
    const el = e.target;
    if (!el || el.type !== "file" || !el.hasAttribute("data-file-seen")) return;
    el._ssSeenAtChange = el.getAttribute("data-file-seen");
    el._ssUnconfirmed = true;
  }, true);
  window.ss.resendFiles = () => setTimeout(() => {
    document.querySelectorAll('input[type="file"][data-file-seen]').forEach((el) => {
      if (!el._ssUnconfirmed) return;
      if (el.getAttribute("data-file-seen") !== el._ssSeenAtChange || !el.files || el.files.length === 0) { el._ssUnconfirmed = false; return; }
      el.dispatchEvent(new Event("change", { bubbles: true }));
    });
  }, 1500);
})();

// Uploads (UploadBar.razor): videos, class recordings, materials, attachments. The browser sends the file itself to
// /upload/… and draws the progress; nothing depends on the live connection while the file travels, and the screen is
// kept awake where the device allows it. The server answers 204 or JSON, or a message to show. The page is told when
// it starts and when it is over, again and again until it hears (the connection may be down at that moment).
//   ss.upload.start(o, page)  — a form's button sends the file chosen in o.input (one file).
//   ss.upload.attach(o, page) — the files are sent as soon as they are chosen in o.input (up to o.files of them, one
//                               after the other), which is what a phone's file picker needs: no tap has to reach the
//                               server first.
(function () {
  const MAX = 2000000000 - 1048576;
  const size = (n) => n >= 1073741824 ? (n / 1073741824).toFixed(2) + " GB" : n >= 1048576 ? (n / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(n / 1024)) + " KB";
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text) e.textContent = text; return e; };
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  const refuse = (o, file) =>
    file.size === 0 ? `${file.name} is empty. Choose another file.`
    : o.max && file.size > o.max ? `${file.name} is larger than ${Math.round(o.max / 1000000)} MB. Choose a smaller file.`
    : file.size > MAX ? `${file.name} is larger than 2 GB. Choose a smaller file.` : null;

  // A phone photo is 5 to 12 MB and far larger than any screen. Where the page asks for it (o.shrink), a JPEG
  // photo over 1 MB (not PNG or WebP: those may be see-through or moving, which a redrawn JPEG would lose) is redrawn at most 2400 px on its longer side before it is sent: quicker on a weak connection and
  // lighter to keep. Anything that goes wrong, or a result that is not smaller, sends the original untouched.
  const SHRINK_OVER = 1000000, SHRINK_SIDE = 2400;
  const shrink = async (file) => {
    if (file.type !== "image/jpeg" || file.size <= SHRINK_OVER || !window.createImageBitmap) return file;
    try {
      const picture = await createImageBitmap(file, { imageOrientation: "from-image" });
      const scale = Math.min(1, SHRINK_SIDE / Math.max(picture.width, picture.height));
      const canvas = document.createElement("canvas");
      canvas.width = Math.round(picture.width * scale); canvas.height = Math.round(picture.height * scale);
      canvas.getContext("2d").drawImage(picture, 0, 0, canvas.width, canvas.height);
      if (picture.close) picture.close();
      const blob = await new Promise((yes) => canvas.toBlob(yes, "image/jpeg", 0.85));
      if (!blob || blob.size >= file.size) return file;
      return new File([blob], file.name.replace(/\.[^.]+$/, "") + ".jpg", { type: "image/jpeg" });
    } catch { return file; }
  };

  // Sends the files one after the other. Returns nothing: the page hears through page.Started / page.Ended.
  function run(o, page, bar, files) {
    const name = el("p", "upload-name");
    const track = el("div", "progress-bar"), fill = el("span");
    track.setAttribute("role", "progressbar"); track.setAttribute("aria-label", "Upload progress");
    track.setAttribute("aria-valuemin", "0"); track.setAttribute("aria-valuemax", "100");
    track.append(fill);
    const status = el("span", "upload-status");
    const stop = el("button", "btn btn-secondary btn-sm", "Cancel upload"); stop.type = "button";
    const row = el("div", "upload-row"); row.append(status, stop);
    bar.replaceChildren(name, track, row);
    bar.hidden = false;
    // On a phone the bar may be below the fold of the form: bring it into view.
    bar.scrollIntoView({ block: "center", behavior: window.matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });

    const run = Date.now().toString(36) + Math.random().toString(36).slice(2); // lets the page ignore a repeated "Ended"
    const done = []; // what the server answered for each file sent
    let xhr = null, lock = null, over = false, cancelled = false;
    bar._busy = true;
    const awake = async () => { try { if (!over && navigator.wakeLock && document.visibilityState === "visible") lock = await navigator.wakeLock.request("screen"); } catch { /* not allowed: carry on */ } };
    const leaving = (e) => { e.preventDefault(); e.returnValue = ""; };
    const abort = () => { cancelled = true; if (xhr) xhr.abort(); };
    const watch = setInterval(() => { if (!bar.isConnected) abort(); }, 1000); // the form was closed
    // One call at a time and in order, each repeated until the page has heard it.
    let said = Promise.resolve();
    const tell = (method, ...args) => said = said.then(async () => {
      for (let i = 0; i < 150 && bar.isConnected; i++) {
        try {
          const call = page.invokeMethodAsync(method, ...args);
          call.catch(() => {});
          await Promise.race([call, new Promise((_, no) => setTimeout(no, 8000))]);
          return;
        } catch { await wait(2000); }
      }
    });
    const finish = (ok, message) => {
      if (over) return;
      over = true;
      clearInterval(watch);
      document.removeEventListener("visibilitychange", awake);
      window.removeEventListener("beforeunload", leaving);
      if (lock) lock.release().catch(() => {});
      bar._busy = false;
      if (ok) { fill.style.width = "100%"; track.setAttribute("aria-valuenow", "100"); status.textContent = "Uploaded."; stop.hidden = true; }
      else bar.hidden = true;
      tell("Ended", run, ok, message, done).then(() => { if (!bar._busy) bar.hidden = true; });
    };
    const send = async (index) => {
      if (cancelled) return finish(false, "Upload cancelled.");
      if (index >= files.length) return finish(true, null);
      let file = files[index];
      if (o.shrink) {
        name.textContent = file.name; status.textContent = "Getting the picture ready…";
        file = await shrink(file);
        if (cancelled) return finish(false, "Upload cancelled.");
      }
      const problem = refuse(o, file);
      if (problem) return finish(false, problem);
      name.textContent = files.length > 1 ? `${file.name} (${index + 1} of ${files.length})` : file.name;
      fill.style.width = "0%"; track.setAttribute("aria-valuenow", "0"); status.textContent = "Starting…";

      const form = new FormData();
      for (const [k, v] of Object.entries(o.fields || {})) form.append(k, v);
      // Some phones give a .mov no type.
      const typed = !file.type && /\.mov$/i.test(file.name) ? file.slice(0, file.size, "video/quicktime") : file;
      form.append("file", typed, file.name);

      xhr = new XMLHttpRequest();
      xhr.upload.addEventListener("progress", (e) => {
        if (!e.lengthComputable || e.total === 0) return;
        const percent = Math.min(100, Math.floor((e.loaded / e.total) * 100));
        fill.style.width = percent + "%";
        track.setAttribute("aria-valuenow", String(percent));
        status.textContent = e.loaded >= e.total ? "Saving… this can take a moment." : `${percent}% · ${size(e.loaded)} of ${size(e.total)}`;
      });
      xhr.addEventListener("load", () => {
        // A signed-out session is sent to the sign-in page, which also answers 200: only JSON counts as an answer.
        const json = /json/i.test(xhr.getResponseHeader("Content-Type") || "");
        if (xhr.status === 204 || (xhr.status === 200 && json)) { done.push(xhr.status === 200 ? xhr.responseText : ""); return go(index + 1); }
        let message = null;
        if (json) try { message = JSON.parse(xhr.responseText).message; } catch { /* not JSON after all */ }
        if (!message && (xhr.status === 401 || xhr.status === 200 || /\/login/.test(xhr.responseURL || ""))) message = "Your session has ended. Please sign in again.";
        if (!message && xhr.status === 413) message = "This file is too large.";
        finish(false, message || "The upload failed. Please try again.");
      });
      xhr.addEventListener("error", () => finish(false, "The upload stopped. Check your connection and try again."));
      xhr.addEventListener("abort", () => finish(false, "Upload cancelled."));
      xhr.open("POST", o.url);
      xhr.setRequestHeader("X-Upload", "1");
      xhr.send(form);
    };

    // send waits for the picture to be made lighter: whatever goes wrong in it ends the upload, never leaves it "busy".
    const go = (index) => send(index).catch(() => finish(false, "The upload failed. Please try again."));
    stop.addEventListener("click", abort);
    document.addEventListener("visibilitychange", awake);
    window.addEventListener("beforeunload", leaving);
    awake();
    tell("Started");
    go(0);
  }

  const attached = {};
  document.addEventListener("change", (e) => {
    const input = e.target, known = input && input.type === "file" && input.id ? attached[input.id] : null;
    if (!known) return;
    const bar = document.getElementById(known.o.bar);
    const files = Array.from(input.files || []).slice(0, known.o.files || 1);
    if (!bar || files.length === 0 || bar._busy) return;
    run(known.o, known.page, bar, files);
    input.value = ""; // the same file can be chosen again
  });

  // A picture pasted while an input that takes pasted pictures is on the page (o.paste) is sent like a chosen one.
  document.addEventListener("paste", (e) => {
    const pictures = Array.from((e.clipboardData && e.clipboardData.files) || []).filter((f) => /^image\//.test(f.type));
    // Text copied from a document or a spreadsheet also carries a picture of itself: that is text, and is pasted as text.
    if (pictures.length === 0 || Array.from(e.clipboardData.types || []).includes("text/plain")) return;
    for (const known of Object.values(attached)) {
      const input = document.getElementById(known.o.input), bar = document.getElementById(known.o.bar);
      if (!known.o.paste || !input || input.disabled || !bar || bar._busy) continue;
      e.preventDefault();
      // A pasted picture has no name of its own ("image.png"): the time tells two of them apart.
      const stamp = new Date().toTimeString().slice(0, 8).replace(/:/g, ".");
      run(known.o, known.page, bar, pictures.slice(0, known.o.files || 1).map((f) => new File([f], f.name === "image.png" ? `Pasted picture ${stamp}.png` : f.name, { type: f.type })));
      return;
    }
  });

  window.ss.upload = {
    start(o, page) {
      const input = document.getElementById(o.input), bar = document.getElementById(o.bar);
      const file = input && input.files && input.files[0];
      if (!file || !bar) return o.missing || "Choose a file.";
      if (bar._busy) return "An upload is already running.";
      const problem = refuse(o, file);
      if (problem) return problem;
      run(o, page, bar, [file]);
      return null;
    },
    // Remembered by the input's id, so it still works after the page has drawn the input again.
    attach(o, page) { attached[o.input] = { o, page }; },
  };
})();

// Tab bars (role="tablist", e.g. PillTabs and .tabs): Left/Right/Home/End move to and select the neighbouring tab,
// following the WAI-ARIA tabs pattern (automatic activation).
document.addEventListener("keydown", (e) => {
  const tab = e.target && e.target.closest && e.target.closest('[role="tab"]');
  const list = tab && tab.closest('[role="tablist"]');
  if (!list || !["ArrowLeft", "ArrowRight", "Home", "End"].includes(e.key)) return;
  const tabs = Array.from(list.querySelectorAll('[role="tab"]:not([disabled])'));
  const i = tabs.indexOf(tab);
  const rtl = getComputedStyle(list).direction === "rtl";
  const step = (e.key === "ArrowRight") !== rtl ? 1 : -1;
  const next = e.key === "Home" ? tabs[0] : e.key === "End" ? tabs[tabs.length - 1] : tabs[(i + step + tabs.length) % tabs.length];
  if (!next || next === tab) return;
  e.preventDefault();
  next.focus();
  next.click();
});

// "Print or save as PDF" on receipts, slips and reports. A listener here, not an onclick attribute: the site's
// Content-Security-Policy does not run script written into a page.
document.addEventListener("click", (e) => {
  if (e.target && e.target.closest && e.target.closest("[data-print]")) window.print();
});

// Sign-in: the eye button shows or hides the password (as in the mobile app); the field keeps its value and focus.
document.addEventListener("click", (e) => {
  const btn = e.target && e.target.closest && e.target.closest("[data-toggle-password]");
  if (!btn) return;
  const input = document.getElementById(btn.getAttribute("data-toggle-password"));
  if (!input) return;
  const show = input.type === "password";
  input.type = show ? "text" : "password";
  btn.setAttribute("aria-pressed", show ? "true" : "false");
  btn.setAttribute("aria-label", show ? "Hide password" : "Show password");
  btn.classList.toggle("on", show);
  input.focus({ preventScroll: true });
});

// While a test is being taken (the page carries data-leave-warning), closing or reloading the page asks first. The
// browser words the question itself. The clock is the server's and keeps running either way.
window.addEventListener("beforeunload", (e) => {
  if (!document.querySelector("[data-leave-warning]")) return;
  e.preventDefault();
  e.returnValue = "";
});
