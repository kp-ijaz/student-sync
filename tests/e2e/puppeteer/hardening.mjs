// The serious audit findings of 2026-12-30, as a teacher meets them on screen:
//   1. A class that has not started offers no "Mark as completed" or "Mark as live", and the server refuses both.
//   2. A class that has taken place still offers "Mark as completed".
//   3. The student picker on "Add classes" lists the teacher's own students only and says so.
// Books two classes for the demo teacher (Priya) and her student (Fatima) through the API and cancels them at the end.
// Needs the API and web running with the demo data. Run: node puppeteer/hardening.mjs
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
async function api(email) {
  const l = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
  const headers = { Authorization: `Bearer ${l.accessToken}`, "Content-Type": "application/json" };
  const call = async (method, p, body) => { const r = await fetch(`${API}/api/v1/${p}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
    const t = await r.text(); return { ok: r.ok, status: r.status, body: t ? JSON.parse(t) : null }; };
  return { user: l.user, get: (p) => call("GET", p), post: (p, b) => call("POST", p, b ?? {}) };
}
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);
const buttons = (page) => page.evaluate(() => [...document.querySelectorAll("button, a.btn")].map((b) => b.textContent.trim()).filter(Boolean));
const day = (offset) => new Date(Date.now() + offset * 86400000).toISOString().slice(0, 10);

const admin = await api(users.admin), priya = await api(users.privateTeacher), fatima = await api(users.fatima);
const tag = Date.now().toString(36);
const book = async (offset, time) => {
  const r = await admin.post("sessions", { title: `Hardening ${tag}`, sessionType: "OneToOne", teacherId: priya.user.id, studentIds: [fatima.user.id],
    timeZoneId: "Asia/Dubai", localDate: day(offset), localStartTime: time, durationMinutes: 30, deliveryMode: "Online" });
  if (!r.ok) throw new Error(`Could not book a class: ${r.status} ${JSON.stringify(r.body)}`);
  return r.body.sessionIds[0];
};
const coming = await book(9, "05:10:00"), past = await book(-2, "05:10:00");

const browser = await launch();
try {
  for (const [size, viewport] of [["phone", viewports.mobile], ["desktop", viewports.desktop]]) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewport);
    await signIn(page, users.privateTeacher);

    await page.goto(`${BASE_URL}/sessions/${coming}`, { waitUntil: "networkidle0" });
    await sleep(600);
    let seen = await buttons(page);
    check(`${size}: a class to come offers no "Mark as completed"`, !seen.some((b) => /mark as completed/i.test(b)), seen.join(" | ").slice(0, 200));
    check(`${size}: a class to come offers no "Mark as live"`, !seen.some((b) => /mark as live/i.test(b)));
    check(`${size}: class page fits the screen`, await noOverflow(page));
    await screenshot(page, `hardening-coming-${size}`);

    await page.goto(`${BASE_URL}/sessions/${past}`, { waitUntil: "networkidle0" });
    await sleep(600);
    seen = await buttons(page);
    check(`${size}: a class that took place offers "Mark as completed"`, seen.some((b) => /mark as completed/i.test(b)), seen.join(" | ").slice(0, 200));

    await page.goto(`${BASE_URL}/sessions/new`, { waitUntil: "networkidle0" });
    await sleep(600);
    const text = await page.evaluate(() => document.body.innerText);
    check(`${size}: the picker says whose students these are`, /These are your own students/.test(text));
    const listed = await page.evaluate(() => [...document.querySelectorAll(".planner-student strong")].map((s) => s.textContent.trim()));
    const mine = (await priya.get("students/lookup")).body.map((s) => s.name);
    const everyone = (await admin.get("students/lookup")).body.map((s) => s.name);
    check(`${size}: only the teacher's own students are listed`, listed.length > 0 && listed.every((n) => mine.includes(n)) && mine.length < everyone.length,
      `${listed.length} listed, ${mine.length} own, ${everyone.length} in the centre`);
    check(`${size}: add-classes page fits the screen`, await noOverflow(page));
    await screenshot(page, `hardening-picker-${size}`);

    check(`${size}: no console errors`, consoleErrors.length === 0, consoleErrors.join("; ").slice(0, 300));
    check(`${size}: no failed requests`, failedRequests.length === 0, failedRequests.join("; ").slice(0, 300));
    await page.close();
  }

  // The server is the rule; the missing buttons are only a courtesy.
  const early = await priya.post(`sessions/${coming}/status`, { status: "Completed" });
  check("the server refuses to complete a class before it starts", early.status === 422 && early.body?.code === "class_not_started", `${early.status}`);
  const live = await priya.post(`sessions/${coming}/status`, { status: "Live" });
  check("the server refuses to mark a class live days ahead", live.status === 422 && live.body?.code === "class_not_on_now", `${live.status}`);
} catch (e) {
  check("script ran to the end", false, String(e).slice(0, 300));
} finally {
  await browser.close();
  for (const id of [coming, past]) await admin.post(`sessions/${id}/cancel`, { reason: "Browser test finished." });
}

// A teacher cannot book a class with a student they do not teach.
const own = (await priya.get("students/lookup")).body.map((s) => s.id);
const other = (await admin.get("students/lookup")).body.find((s) => !own.includes(s.id));
if (other) {
  const r = await priya.post("sessions", { title: `Hardening ${tag}`, sessionType: "OneToOne", studentIds: [other.id], timeZoneId: "Asia/Dubai", localDate: day(11), localStartTime: "05:10:00",
    durationMinutes: 30, deliveryMode: "Online" });
  check("the server refuses a teacher booking someone else's student", r.status === 400, `${r.status}`);
  if (r.ok) for (const id of r.body.sessionIds) await admin.post(`sessions/${id}/cancel`, { reason: "Browser test finished." });
}

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
process.exit(failed.length ? 1 : 0);
