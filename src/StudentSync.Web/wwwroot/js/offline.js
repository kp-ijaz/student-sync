// The offline page (/offline.html, shown by the service worker when there is no connection): lists the notes saved on
// this device for offline reading and makes "Try again" reload. A file of its own, kept by the service worker, because
// the site's Content-Security-Policy does not run script written into a page.
document.getElementById("retry")?.addEventListener("click", () => location.reload());
(function () {
  const owner = localStorage.getItem("ss-offline-owner");
  const notes = owner ? JSON.parse(localStorage.getItem("ss-offline-" + owner) || "{}") : {};
  const host = document.getElementById("notes");
  const entries = Object.values(notes);
  if (entries.length === 0) { host.innerHTML = '<p class="small muted">No notes saved for offline reading.</p>'; return; }
  for (const n of entries) {
    const art = document.createElement("article");
    art.className = "card tight"; art.style.marginBottom = "12px";
    const h = document.createElement("h2"); h.textContent = n.title; art.appendChild(h);
    const body = document.createElement("div"); body.className = "prose";
    // Content was sanitised on the server when it was saved.
    body.innerHTML = n.html; art.appendChild(body);
    host.appendChild(art);
  }
})();
