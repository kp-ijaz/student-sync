// The class day in the browser (owner request 2026-12-29):
//   1. Times follow the device: a student whose phone is in India sees India time, then Saudi time after "travelling".
//   2. The student's home always shows the next class, counts down, and says plainly when the class link is missing;
//      Join appears by itself (no reload) once the teacher adds their class link, and opens the link in a new tab.
//   3. Doubt Centre: three counts by whose turn it is, for the student and the teacher, and a count on the menu.
//   4. A teacher with no class link is told on their home and adds it on Profile; the admin sees who has none.
//   5. Pages left open update by themselves; the new screens pass axe (WCAG 2.1 AA, serious/critical).
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/class-day.mjs
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

async function api(email) {
  const login = await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) });
  if (!login.ok) throw new Error(`sign-in failed for ${email}: ${login.status}`);
  const { accessToken, user } = await login.json();
  const headers = { "Content-Type": "application/json", Authorization: `Bearer ${accessToken}` };
  const call = async (method, path, body) => {
    const res = await fetch(`${API}/api/v1/${path}`, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
    const text = await res.text();
    return { ok: res.ok, status: res.status, body: text ? JSON.parse(text) : null };
  };
  return { user, get: (p) => call("GET", p), post: (p, b) => call("POST", p, b ?? {}), put: (p, b) => call("PUT", p, b), del: (p) => call("DELETE", p) };
}

const axeSource = fs.readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../node_modules/axe-core/axe.min.js"), "utf8");
const axe = async (page, label) => {
  await page.evaluate(axeSource);
  const result = await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }));
  const bad = result.violations.filter((v) => v.impact === "serious" || v.impact === "critical");
  check(`axe ${label}: no serious/critical violations`, bad.length === 0, bad.map((v) => `${v.id} (${v.nodes.length}): ${v.nodes.map((n) => n.target.join(" ")).join(" ; ")}`).join(", "));
};
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);
const text = (page, sel) => page.$eval(sel, (el) => el.textContent.replace(/\s+/g, " ").trim()).catch(() => null);

const admin = await api(users.admin);
const priya = await api(users.privateTeacher);
const fatima = await api(users.fatima);
const tag = Date.now().toString(36);
const room = `https://meet.example.test/priya-${tag}`;
const linkBefore = (await priya.get("teachers/me/class-link")).body.meetingUrl;
const zoneBefore = fatima.user.timeZoneId;
const teacherZoneBefore = priya.user.timeZoneId; // signing in from this machine moves the account to its zone
let sessionId = null, doubtId = null;

const browser = await launch();
const teacherBrowser = await launch();
const adminBrowser = await launch();
const homeBrowser = await launch(); // its own browser: a sign-in is shared by every tab of one browser
const errors = [];
try {
  // ---- set-up: Priya has no class link; a class with Fatima starts in a few minutes, booked without a link ----
  await priya.put("teachers/me/class-link", { meetingUrl: "" });
  const teacher = (await admin.get("teachers?pageSize=100")).body.items.find((t) => t.email === users.privateTeacher);
  for (const minutes of [9, 40, 75, 110]) {
    const start = new Date(Date.now() + minutes * 60000 + 4 * 3600000); // wall clock in the UAE (UTC+4, no DST)
    const made = await admin.post("sessions/batch", { items: [{ title: `Chemistry · class day ${tag}`, sessionType: "OneToOne", teacherId: teacher.id, subjectId: teacher.subjects[0].id,
      studentIds: [fatima.user.id], timeZoneId: "Asia/Dubai", localDate: start.toISOString().slice(0, 10), localStartTime: start.toISOString().slice(11, 16) + ":00", durationMinutes: 30, deliveryMode: "Online" }] });
    if (made.ok) { sessionId = made.body.sessionIds[0]; break; }
    console.log(`      (could not book in ${minutes} min: ${made.status} ${JSON.stringify(made.body).slice(0, 160)})`);
  }
  if (!sessionId) throw new Error("No free time to book the test class");
  const session = (await admin.get(`sessions/${sessionId}`)).body;
  const startsIn = Math.round((new Date(session.startUtc) - Date.now()) / 60000);
  check("a class booked without a link has nothing to join yet", session.joinUrl === null, `starts in ${startsIn} min`);

  // ---- 1. times follow the device ----
  const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
  await page.emulateTimezone("Asia/Kolkata");
  await signIn(page, users.fatima);
  await page.waitForFunction(() => document.querySelector(".home-head .caption")?.textContent.includes("India time"), { timeout: 20000 }).catch(() => {});
  check("a phone in India shows India time", (await text(page, ".home-head .caption") ?? "").includes("India time"), await text(page, ".home-head .caption"));
  const clock = (zone) => new Intl.DateTimeFormat("en-US", { timeZone: zone, hour: "numeric", minute: "2-digit", hour12: true }).format(new Date(session.startUtc));
  await page.waitForSelector(".next-card", { timeout: 20000 }).catch(() => {});
  let card = await text(page, ".next-card");
  check("the next class is on the home with its time in India", !!card && card.includes(`class day ${tag}`) && card.includes(clock("Asia/Kolkata")), card);

  await page.emulateTimezone("Asia/Riyadh"); // the student travels: the same phone is now in Saudi Arabia
  await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await page.waitForFunction(() => document.querySelector(".home-head .caption")?.textContent.includes("Saudi time"), { timeout: 20000 }).catch(() => {});
  card = await text(page, ".next-card");
  check("after travelling the same class shows in Saudi time", (await text(page, ".home-head .caption") ?? "").includes("Saudi time") && !!card && card.includes(clock("Asia/Riyadh")), card);
  check("the account took the device's zone", (await (await api(users.fatima)).get("me")).body.timeZoneId === "Asia/Riyadh");

  // Two devices on one account (a parent at home in Kerala opens it on a computer): each keeps its own time on screen.
  const home = await newPage(homeBrowser, viewports.desktop);
  await home.page.emulateTimezone("Asia/Kolkata");
  await signIn(home.page, users.fatima);
  await home.page.waitForFunction(() => document.querySelector(".home-head .caption")?.textContent.includes("India time"), { timeout: 20000 }).catch(() => {});
  check("a second device in India shows India time", ((await text(home.page, ".home-head .caption")) ?? "").includes("India time"));
  await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await sleep(2500); // time for a reload, if one were (wrongly) to happen
  card = await text(page, ".next-card");
  check("the phone in Saudi Arabia still shows Saudi time", ((await text(page, ".home-head .caption")) ?? "").includes("Saudi time") && !!card && card.includes(clock("Asia/Riyadh")), await text(page, ".home-head .caption"));
  await home.page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await sleep(2500);
  check("and the computer in India still shows India time", ((await text(home.page, ".home-head .caption")) ?? "").includes("India time"));
  errors.push(...home.consoleErrors, ...home.failedRequests);
  await home.page.close();

  // ---- 2. the next class and Join ----
  const first = startsIn <= 15;
  check("with no class link the card says so plainly", !!card && (first ? card.includes("has not added the class link") : card.includes("Join button will appear")), card);
  check("it counts down", !!card && /Starts in \d|Starting now/.test(card), card);
  check("no Join button before there is a link", (await page.$(".next-card a.join-btn")) === null);
  if (first) check("the notice offers to message the teacher", (await page.$(".next-card-note.warn a[href='/messages']")) !== null);
  await axe(page, "student home, no link (phone)");
  check("the home fits a phone", await noOverflow(page));
  await screenshot(page, "class-day-home-nolink-mobile");

  await priya.put("teachers/me/class-link", { meetingUrl: room }); // the teacher adds their class link once
  if (first) {
    await page.waitForSelector(".next-card a.join-btn", { timeout: 100000 }).catch(() => {});
    const join = await page.$eval(".next-card a.join-btn", (a) => ({ href: a.href, target: a.target, rel: a.rel, label: a.textContent.trim() })).catch(() => null);
    check("Join appears by itself once the teacher adds their link", !!join && join.href === room, JSON.stringify(join));
    check("Join opens the class link in a new tab, safely", !!join && join.target === "_blank" && join.rel.includes("noopener"), JSON.stringify(join));
  } else {
    await page.waitForFunction(() => document.querySelector(".next-card")?.textContent.includes("Join opens here at"), { timeout: 100000 }).catch(() => {});
    card = await text(page, ".next-card");
    check("once the teacher adds their link the card says when Join opens", !!card && card.includes("Join opens here at"), card);
  }
  await screenshot(page, "class-day-home-join-mobile");
  await axe(page, "student home, Join open (phone)");
  for (const [name, viewport] of Object.entries(viewports)) {
    await page.setViewport(viewport);
    await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
    await page.waitForSelector(".next-card", { timeout: 20000 }).catch(() => {});
    check(`${name}: home fits and shows the next class`, (await noOverflow(page)) && !!(await page.$(".next-card")));
    await screenshot(page, `class-day-home-${name}`);
  }
  await page.goto(`${BASE_URL}/sessions/${sessionId}`, { waitUntil: "networkidle0" });
  const onClassPage = await page.$$eval("a", (as, r) => as.some((a) => a.href === r), room);
  check("the class page has the same Join link (when it can be joined)", first ? onClassPage : true);

  // ---- 3. doubts: whose turn it is ----
  const chemistry = (await fatima.get("academics/subjects")).body.find((s) => s.name === "Chemistry");
  doubtId = (await fatima.post("doubts", { title: `Class day doubt ${tag}`, description: "Why is water polar?", subjectId: chemistry.id, isPrivate: true })).body.id;
  await page.setViewport(viewports.mobile);
  await page.goto(`${BASE_URL}/doubts`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".doubt-counts", { timeout: 20000 }).catch(() => {});
  const counts = async () => page.$$eval(".doubt-counts li", (lis) => lis.map((li) => ({ n: Number(li.querySelector("strong").textContent), label: li.querySelector("span").textContent, mine: li.classList.contains("mine") })));
  let c = await counts();
  check("student: three counts, in plain words", c.length === 3 && c[0].label.includes("answered") && c[1].label.includes("waiting for your teacher") && c[2].label === "solved", JSON.stringify(c));
  const waitingBefore = c[1]?.n ?? 0, answeredBefore = c[0]?.n ?? 0;
  const cardOf = (title) => page.$$eval(".doubt-card", (cards, t) => { const el = cards.find((x) => x.textContent.includes(t)); return el ? { text: el.textContent.replace(/\s+/g, " ").trim(), section: el.closest("section")?.getAttribute("aria-labelledby") } : null; }, title);
  let d = await cardOf(`Class day doubt ${tag}`);
  check("student: a new doubt is under “Waiting for your teacher”", !!d && d.section === "theirs-h" && d.text.includes("Waiting for your teacher"), JSON.stringify(d));
  check("the doubts page fits a phone", await noOverflow(page));
  await screenshot(page, "class-day-doubts-student-waiting-mobile");
  await axe(page, "student doubts (phone)");

  // the teacher sees it as theirs to answer
  const t = await newPage(teacherBrowser, viewports.desktop);
  await t.page.emulateTimezone("Asia/Dubai");
  await signIn(t.page, users.privateTeacher);
  await t.page.goto(`${BASE_URL}/doubts`, { waitUntil: "networkidle0" });
  await t.page.waitForSelector(".doubt-counts", { timeout: 20000 }).catch(() => {});
  const tc = await t.page.$$eval(".doubt-counts li", (lis) => lis.map((li) => ({ n: Number(li.querySelector("strong").textContent), label: li.querySelector("span").textContent, mine: li.classList.contains("mine") })));
  check("teacher: counts read “to answer / waiting for the student / solved”", tc.length === 3 && tc[0].label === "to answer" && tc[0].n >= 1 && tc[0].mine && tc[1].label === "waiting for the student", JSON.stringify(tc));
  const td = await t.page.$$eval(".doubt-card", (cards, title) => { const el = cards.find((x) => x.textContent.includes(title)); return el ? { text: el.textContent.replace(/\s+/g, " ").trim(), section: el.closest("section")?.getAttribute("aria-labelledby") } : null; }, `Class day doubt ${tag}`);
  check("teacher: the doubt is under “To answer”", !!td && td.section === "mine-h" && td.text.includes("Answer needed"), JSON.stringify(td));
  const badge = await t.page.$$eval(".sidebar a[href='/doubts'] .nav-count", (els) => els.map((e) => e.textContent.trim())[0] ?? null);
  check("teacher: the menu shows how many doubts are theirs to answer", badge !== null && Number(badge) >= 1, `badge ${badge}`);
  await screenshot(t.page, "class-day-doubts-teacher-desktop");
  await axe(t.page, "teacher doubts (desktop)");

  // the teacher answers: it becomes the student's turn
  // The teacher's page is left open: a follow-up from the student shows there by itself.
  await fatima.post(`doubts/${doubtId}/replies`, { body: "And why is the molecule bent?", markAnswered: false });
  const followUp = await t.page.waitForFunction((t) => [...document.querySelectorAll("section[aria-labelledby='mine-h'] .doubt-card")].some((c) => c.textContent.includes(t) && c.textContent.includes("1 reply")), { timeout: 30000 }, `Class day doubt ${tag}`).then(() => true, () => false);
  check("teacher: a follow-up shows on their open page by itself", followUp);
  // The student's page is left open: the answer must arrive by itself, with no reload.
  const sentAt = Date.now();
  await priya.post(`doubts/${doubtId}/replies`, { body: "Oxygen pulls the shared electrons closer.", markAnswered: true });
  const arrived = await page.waitForFunction((t) => [...document.querySelectorAll("section[aria-labelledby='mine-h'] .doubt-card")].some((c) => c.textContent.includes(t)), { timeout: 80000 }, `Class day doubt ${tag}`).then(() => true, () => false);
  check("student: the answer shows on the open page by itself", arrived, `${Math.round((Date.now() - sentAt) / 1000)} s`);
  c = await counts();
  d = await cardOf(`Class day doubt ${tag}`);
  check("student: once answered it moves to “Answered: read and confirm”", !!d && d.section === "mine-h" && d.text.includes("Read the answer") && c[0].n === answeredBefore + 1 && c[0].mine && c[1].n === waitingBefore - 1, JSON.stringify({ d, c }));
  await screenshot(page, "class-day-doubts-student-answered-mobile");
  await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".home-needs", { timeout: 20000 }).catch(() => {});
  const needs = await text(page, ".home-needs");
  check("student home: the next class is first on a phone", await page.evaluate(() => { const a = document.querySelector(".next-card"), b = document.querySelector(".home-needs"); return !!a && !!b && a.getBoundingClientRect().top < b.getBoundingClientRect().top; }));
  check("student home: “Needs you” says there is an answer to read", !!needs && /doubts? answered/.test(needs), needs);
  const told = (await fatima.get("notifications?pageSize=20")).body;
  const toldItems = Array.isArray(told) ? told : told?.items ?? [];
  check("the student was notified of the reply", toldItems.some((n) => n.link === `/doubts/${doubtId}` && n.title === "Your teacher replied"), `${toldItems.length} notifications`);

  // ---- 4. a teacher with no class link is told, and adds it on Profile ----
  await priya.put("teachers/me/class-link", { meetingUrl: "" });
  await t.page.goto(`${BASE_URL}/teacher`, { waitUntil: "networkidle0" });
  await t.page.waitForSelector(".warn-panel", { timeout: 20000 }).catch(() => {});
  check("teacher home: “Add your class link” when there is none", ((await text(t.page, ".warn-panel")) ?? "").includes("Add your class link"), await text(t.page, ".warn-panel"));
  await screenshot(t.page, "class-day-teacher-nolink-desktop");
  await axe(t.page, "teacher home (desktop)");

  // the admin sees who has no class link
  const a = await newPage(adminBrowser, viewports.desktop);
  await signIn(a.page, users.admin);
  await a.page.waitForSelector(".home-needs", { timeout: 20000 }).catch(() => {});
  const adminNeeds = await text(a.page, ".home-needs");
  check("admin home: told that a teacher has no class link", !!adminNeeds && adminNeeds.includes("no class link"), adminNeeds);
  // The notice opens exactly those teachers.
  const noticeHref = await a.page.$$eval(".home-needs a", (as) => as.map((x) => x.getAttribute("href")).find((h) => h && h.includes("show=no-link")) ?? null);
  check("admin home: the notice opens the teachers it is about", noticeHref === "/admin/teachers?show=no-link", String(noticeHref));
  await a.page.goto(`${BASE_URL}/admin/teachers?show=no-link`, { waitUntil: "networkidle0" });
  await a.page.waitForFunction(() => document.body.textContent.includes("Showing teachers with classes"), { timeout: 20000 }).catch(() => {});
  const only = await a.page.evaluate(() => ({ note: document.body.textContent.includes("Showing teachers with classes in the next 2 weeks and no class link"), priya: document.body.textContent.includes("Priya Nair") }));
  check("admin: the filtered list explains itself and has the teacher", only.note && only.priya, JSON.stringify(only));
  await screenshot(a.page, "class-day-admin-teachers-nolink-desktop");
  await a.page.goto(`${BASE_URL}/admin/teachers`, { waitUntil: "networkidle0" });
  await a.page.waitForFunction(() => document.body.textContent.includes("Priya"), { timeout: 20000 }).catch(() => {});
  const marked = await a.page.evaluate(() => [...document.querySelectorAll(".badge")].filter((b) => b.textContent.trim() === "No class link").map((b) => (b.closest("tr, li, article, .person-card, .card")?.textContent ?? "").replace(/\s+/g, " ")).some((row) => row.includes("Priya")));
  check("admin: Teachers marks who has no class link", marked);
  await screenshot(a.page, "class-day-admin-teachers-desktop");
  errors.push(...a.consoleErrors, ...a.failedRequests);
  await t.page.goto(`${BASE_URL}/profile#class-link`, { waitUntil: "networkidle0" });
  await t.page.waitForSelector("#pcl", { timeout: 20000 });
  await sleep(800); // the page becomes interactive
  await t.page.click("#pcl", { clickCount: 3 });
  await t.page.type("#pcl", room);
  await t.page.keyboard.press("Tab"); // leaving the field commits what was typed
  await t.page.$$eval("#class-link button", (bs) => bs.find((b) => b.textContent.includes("Save class link")).click());
  await t.page.waitForFunction(() => document.body.textContent.includes("Class link saved"), { timeout: 15000 }).catch(() => {});
  check("teacher: the class link is saved from Profile", (await priya.get("teachers/me/class-link")).body.meetingUrl === room);
  await t.page.goto(`${BASE_URL}/teacher`, { waitUntil: "networkidle0" });
  await sleep(1500);
  check("teacher home: the notice is gone once the link is there", !((await text(t.page, ".warn-panel")) ?? "").includes("Add your class link"));
  await t.page.setViewport(viewports.mobile);
  await t.page.goto(`${BASE_URL}/profile#class-link`, { waitUntil: "networkidle0" });
  check("teacher profile fits a phone", await noOverflow(t.page));
  await screenshot(t.page, "class-day-teacher-profile-mobile");
  await axe(t.page, "teacher profile (phone)");

  errors.push(...consoleErrors, ...failedRequests, ...t.consoleErrors, ...t.failedRequests);
} finally {
  // put the demo data back as it was
  if (doubtId) await admin.del(`doubts/${doubtId}`);
  if (sessionId) await admin.post(`sessions/${sessionId}/cancel`, { reason: "Browser check finished" });
  await priya.put("teachers/me/class-link", { meetingUrl: linkBefore ?? "" });
  await (await api(users.fatima)).put("me/time-zone", { timeZoneId: zoneBefore });
  await (await api(users.privateTeacher)).put("me/time-zone", { timeZoneId: teacherZoneBefore });
  await browser.close();
  await teacherBrowser.close();
  await adminBrowser.close();
  await homeBrowser.close();
}

console.log(errors.length ? `\nConsole errors / failed requests:\n${errors.join("\n")}` : "\nNo console errors or failed requests.");
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed.`);
process.exit(failed.length || errors.length ? 1 : 0);
