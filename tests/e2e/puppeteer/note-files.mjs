// Pictures and videos on a lesson note (owner request 2026-12-30): a note is words, files or both.
//   1. The teacher writes a note on the class page with a picture, a video and a PDF chosen together, and no text:
//      the files go up with the progress bar, are listed with a remove button, and the note is saved as a draft.
//   2. A file that is not a picture, video or PDF is refused and says so.
//   3. Published: the student (phone) sees the picture, plays the video and can open the PDF; before that, nothing.
//   4. The teacher removes the PDF: it leaves the note.
//   5. A student cannot upload a note file, and the address refuses a request without the app's header.
// Books one past class for the demo teacher and student through the API and cancels it at the end.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/note-files.mjs
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const here = path.dirname(fileURLToPath(import.meta.url));
const axeSource = fs.readFileSync(path.resolve(here, "../node_modules/axe-core/axe.min.js"), "utf8");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
async function api(email) {
  const l = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
  const headers = { Authorization: `Bearer ${l.accessToken}`, "Content-Type": "application/json" };
  const call = async (method, p, body) => { const r = await fetch(`${API}/api/v1/${p}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
    const t = await r.text(); return { ok: r.ok, status: r.status, body: t ? JSON.parse(t) : null }; };
  return { user: l.user, get: (p) => call("GET", p), post: (p, b) => call("POST", p, b ?? {}), del: (p) => call("DELETE", p) };
}
const axe = async (page, name) => {
  await page.evaluate(axeSource);
  const v = (await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }))).violations.filter((x) => ["serious", "critical"].includes(x.impact));
  check(`${name}: no serious accessibility findings`, v.length === 0, v.map((x) => `${x.id} ${x.nodes[0]?.target}`).join("; "));
};
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);

// The files: the app's own icon as the picture, a two-second clip made here, a small PDF, and a text file to refuse.
const tag = Date.now().toString(36);
const dir = fs.mkdtempSync(path.join(os.tmpdir(), "ss-note-"));
const picture = path.join(dir, `board ${tag}.png`), video = path.join(dir, `worked example ${tag}.mp4`), pdf = path.join(dir, `sheet ${tag}.pdf`), words = path.join(dir, `words ${tag}.txt`);
fs.copyFileSync(path.resolve(here, "../../../src/StudentSync.Web/wwwroot/icons/icon-192.png"), picture);
fs.writeFileSync(pdf, "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");
fs.writeFileSync(words, "not a picture");
// A photo the size a phone takes (about 12 megapixels of noise, so it does not compress away).
let bigPhoto = path.join(dir, `phone photo ${tag}.jpg`);
try { execFileSync(process.env.FFMPEG ?? "ffmpeg", ["-loglevel", "error", "-f", "lavfi", "-i", "nullsrc=s=4000x3000,geq=random(1)*255:128:128", "-frames:v", "1", "-q:v", "2", "-y", bigPhoto]); }
catch { bigPhoto = null; }
let playable = true;
try { execFileSync(process.env.FFMPEG ?? "ffmpeg", ["-loglevel", "error", "-f", "lavfi", "-i", "testsrc=duration=2:size=320x240:rate=10", "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-y", video]); }
catch { playable = false; fs.writeFileSync(video, Buffer.concat([Buffer.from([0, 0, 0, 0x18]), Buffer.from("ftypisom"), Buffer.alloc(64)])); }

const admin = await api(users.admin), fatima = await api(users.fatima);
const teacher = (await admin.get("teachers?pageSize=100")).body.items.find((t) => t.email === users.privateTeacher);
let sessionId = null;
for (const hoursAgo of [4, 6, 8, 28, 30, 52, 54, 76]) {
  const start = new Date(Date.now() - hoursAgo * 3600000 + 4 * 3600000); // wall clock in the UAE (UTC+4, no DST)
  const made = await admin.post("sessions/batch", { items: [{ title: `Chemistry · note files ${tag}`, sessionType: "OneToOne", teacherId: teacher.id, subjectId: teacher.subjects[0].id,
    studentIds: [fatima.user.id], timeZoneId: "Asia/Dubai", localDate: start.toISOString().slice(0, 10), localStartTime: start.toISOString().slice(11, 14) + "00:00", durationMinutes: 30, deliveryMode: "Online" }] });
  if (made.ok) { sessionId = made.body.sessionIds[0]; break; }
}
if (!sessionId) throw new Error("Could not book a past class for the check.");

const teacherBrowser = await launch(), studentBrowser = await launch();
const errors = [];
const open = async (browser, email, viewport) => {
  const { page } = await newPage(browser, viewport);
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => { if (m.type() === "error" && !/40[04]|Failed to load resource/.test(m.text())) errors.push(m.text()); });
  await signIn(page, email);
  return page;
};
const toasts = (p) => p.evaluate(() => [...document.querySelectorAll(".toast")].map((t) => t.textContent.replace(/\s+/g, " ").trim()).join(" | "));
const listed = (p) => p.evaluate(() => [...document.querySelectorAll("#note-file-list .note-file-name")].map((e) => e.textContent.trim()));
const waitListed = async (p, n, ms = 40000) => { const end = Date.now() + ms; let l = []; while (Date.now() < end) { l = await listed(p); if (l.length >= n) break; await sleep(300); } return l; };
const title = `Board photos ${tag}`;
try {
  // ---- 1. the teacher writes a note that is only files ----
  const t = await open(teacherBrowser, users.privateTeacher, viewports.desktop);
  await t.goto(`${BASE_URL}/sessions/${sessionId}?tab=notes`, { waitUntil: "networkidle0" });
  const newNote = async () => { await t.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.trim() === "New note").click()); await t.waitForSelector("#nfiles"); await sleep(800); };
  await newNote();
  await t.type("#nt", title);
  const input = await t.$("#nfiles");
  await input.uploadFile(picture, video, pdf);
  const three = await waitListed(t, 3);
  check("teacher: a picture, a video and a PDF chosen together are all attached", three.length === 3 && three[0].startsWith("board") && three[1].startsWith("worked example") && three[2].startsWith("sheet"), JSON.stringify(three));
  check("teacher: each file has a remove button with its name", await t.evaluate(() => [...document.querySelectorAll("#note-file-list button")].every((b) => /^Remove /.test(b.getAttribute("aria-label")))));
  await screenshot(t, "note-files-editor-desktop");
  await axe(t, "note editor");

  // ---- 1b. a large photo is made lighter before it is sent; a pasted picture is attached ----
  if (bigPhoto) {
    await input.uploadFile(bigPhoto);
    await waitListed(t, 4);
    const light = await t.evaluate(() => { const li = [...document.querySelectorAll("#note-file-list li")].at(-1); return { name: li.querySelector(".note-file-name").textContent.trim(), size: li.querySelector(".caption").textContent.trim() }; });
    const mb = / MB$/.test(light.size) ? parseFloat(light.size) : parseFloat(light.size) / 1000;
    check("teacher: a large photo is made lighter before it is sent", light.name.endsWith(".jpg") && mb < fs.statSync(bigPhoto).size / 1e6 / 2, `${(fs.statSync(bigPhoto).size / 1e6).toFixed(1)} MB chosen, ${light.size} stored as ${light.name}`);
    await t.evaluate(() => [...document.querySelectorAll("#note-file-list button")].at(-1).click());
    await sleep(300);
  }
  else check("(skipped: no ffmpeg here to make a phone-sized photo)", true);
  // Text copied from a spreadsheet carries a picture of itself: it stays text and nothing is uploaded.
  const kept = await t.evaluate((bytes) => {
    const data = new DataTransfer();
    data.setData("text/plain", "x\ty");
    data.items.add(new File([new Uint8Array(bytes)], "image.png", { type: "image/png" }));
    return document.dispatchEvent(new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true }));
  }, [...fs.readFileSync(picture)]);
  await sleep(1500);
  check("teacher: pasted text that carries a picture of itself stays text", kept === true && (await listed(t)).length === 3);
  await t.evaluate(async (bytes) => {
    const data = new DataTransfer();
    data.items.add(new File([new Uint8Array(bytes)], "image.png", { type: "image/png" }));
    document.dispatchEvent(new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true }));
  }, [...fs.readFileSync(picture)]);
  const pasted = await waitListed(t, 4);
  check("teacher: a pasted picture is attached with a name of its own", pasted.length === 4 && pasted[3].startsWith("Pasted picture"), JSON.stringify(pasted));
  for (const end = Date.now() + 8000; Date.now() < end && !(await t.$("#note-file-list img.file-thumb")); await sleep(300));
  check("teacher: chosen pictures show a small preview", (await t.$$eval("#note-file-list img.file-thumb", (i) => i.filter((e) => e.naturalWidth > 0).length)) >= 1);
  await screenshot(t, "note-files-editor-desktop");
  await t.evaluate(() => [...document.querySelectorAll("#note-file-list button")].at(-1).click());
  await sleep(300);

  // ---- 2. a file of another kind is refused ----
  await input.uploadFile(words);
  let said = ""; for (const end = Date.now() + 15000; Date.now() < end && !said; await sleep(300)) said = await toasts(t);
  check("teacher: a text file is refused and says why", said.length > 0 && (await listed(t)).length === 3, said);

  await t.click("#note-save");
  await t.waitForSelector(".note-files", { timeout: 20000 });
  await sleep(1500);
  const saved = await t.evaluate((title) => {
    const card = [...document.querySelectorAll("article.card")].find((a) => a.querySelector("h2")?.textContent.trim() === title);
    return card && { draft: [...card.querySelectorAll(".badge")].some((b) => b.textContent.trim() === "Draft"), img: !!card.querySelector(".note-file-image img"), naturalWidth: card.querySelector(".note-file-image img")?.naturalWidth ?? 0,
      play: !!card.querySelector(".note-file-play"), doc: card.querySelector(".note-file-doc")?.textContent.replace(/\s+/g, " ").trim() ?? "" };
  }, title);
  check("teacher: the note is saved as a draft with no text", !!saved && saved.draft, JSON.stringify(saved));
  check("teacher: the picture shows, the video offers Play, the PDF can be opened", !!saved && saved.img && saved.naturalWidth > 0 && saved.play && saved.doc.includes("sheet"), JSON.stringify(saved));
  await screenshot(t, "note-files-saved-desktop");

  // ---- 3. the student: nothing while it is a draft, everything once published ----
  const s = await open(studentBrowser, users.fatima, viewports.mobile);
  const studentNote = async () => {
    await s.goto(`${BASE_URL}/sessions/${sessionId}?tab=notes`, { waitUntil: "networkidle0" });
    await sleep(1200);
    return s.evaluate((title) => {
      const h = [...document.querySelectorAll("h3")].find((e) => e.textContent.trim() === title);
      const card = h?.closest("article");
      return card ? { img: card.querySelector(".note-file-image img")?.naturalWidth ?? 0, play: !!card.querySelector(".note-file-play"), doc: !!card.querySelector(".note-file-doc button") } : null;
    }, title);
  };
  check("student: a draft note and its files are not shown", (await studentNote()) === null);
  await t.evaluate((title) => { const card = [...document.querySelectorAll("article.card")].find((a) => a.querySelector("h2")?.textContent.trim() === title);
    [...card.querySelectorAll("button")].find((b) => b.textContent.trim() === "Publish").click(); }, title);
  await sleep(1500);
  let seen = await studentNote();
  for (let i = 0; i < 5 && seen && !seen.img; i++) { await sleep(800); seen = await s.evaluate(() => { const c = document.querySelector(".note-files"); return c ? { img: c.querySelector(".note-file-image img")?.naturalWidth ?? 0, play: !!c.querySelector(".note-file-play"), doc: !!c.querySelector(".note-file-doc button") } : null; }); }
  check("student (phone): the published note shows its picture, a Play button and the PDF", !!seen && seen.img > 0 && seen.play && seen.doc, JSON.stringify(seen));
  check("student (phone): nothing runs off the side", await noOverflow(s));
  await s.$eval(".note-files", (e) => e.scrollIntoView({ block: "center" }));
  await screenshot(s, "note-files-student-mobile");
  await axe(s, "student note");
  await s.$eval(".note-file-play", (b) => b.click());
  await s.waitForSelector("video.note-file-video", { timeout: 15000 }).catch(() => {});
  let v = null;
  for (const end = Date.now() + 15000; Date.now() < end; await sleep(400)) {
    v = await s.$eval("video.note-file-video", (e) => ({ src: !!e.src, ready: e.readyState, duration: e.duration, error: e.error?.code ?? null, width: e.getBoundingClientRect().width, vw: innerWidth })).catch(() => null);
    if (v && (v.ready >= 1 || v.error)) break;
  }
  check("student (phone): Play opens the video in the page", !!v && v.src && v.width <= v.vw && (playable ? v.ready >= 1 && v.duration > 1 : true), JSON.stringify(v) + (playable ? "" : " (no ffmpeg: a stand-in file, playback not checked)"));
  await screenshot(s, "note-files-student-video-mobile");

  // ---- 4. the teacher removes the PDF ----
  await t.evaluate((title) => { const card = [...document.querySelectorAll("article.card")].find((a) => a.querySelector("h2")?.textContent.trim() === title);
    [...card.querySelectorAll("button")].find((b) => b.textContent.trim() === "Edit").click(); }, title);
  await t.waitForSelector("#note-file-list");
  await sleep(600);
  check("teacher: editing lists the note's files", (await listed(t)).length === 3);
  await t.evaluate(() => [...document.querySelectorAll("#note-file-list button")].find((b) => b.getAttribute("aria-label").startsWith("Remove sheet")).click());
  await sleep(300);
  await t.click("#note-save");
  await sleep(2000);
  const after = (await (await api(users.fatima)).get(`sessions/${sessionId}/notes`)).body.find((n) => n.title === title);
  check("the PDF has left the note; the picture and video stay", !!after && after.attachments.length === 2 && after.attachments.every((a) => !a.fileName.startsWith("sheet")), JSON.stringify(after?.attachments.map((a) => a.fileName)));
  await t.setViewport(viewports.mobile);
  await t.reload({ waitUntil: "networkidle0" });
  await sleep(1000);
  await newNote();
  check("teacher (phone): the note form fits the screen", await noOverflow(t));
  await screenshot(t, "note-files-editor-mobile");

  // ---- 5. who may upload ----
  const body = () => { const f = new FormData(); f.append("file", new Blob([fs.readFileSync(picture)], { type: "image/png" }), "x.png"); return f; };
  const cookies = async (page) => (await page.cookies()).map((c) => `${c.name}=${c.value}`).join("; ");
  const asStudent = await fetch(`${BASE_URL}/upload/notes`, { method: "POST", headers: { Cookie: await cookies(s), "X-Upload": "1" }, body: body() });
  check("a student cannot upload a note file", asStudent.status === 403, String(asStudent.status));
  const bare = await fetch(`${BASE_URL}/upload/notes`, { method: "POST", headers: { Cookie: await cookies(t) }, body: body(), redirect: "manual" });
  check("the upload address refuses a request without the app's header", !bare.ok, String(bare.status));
} finally {
  await admin.post(`sessions/${sessionId}/cancel`, { reason: "Browser check finished" });
  await teacherBrowser.close(); await studentBrowser.close();
  fs.rmSync(dir, { recursive: true, force: true });
}
console.log(errors.length ? `\nConsole errors:\n  ${[...new Set(errors)].join("\n  ")}` : "\nNo console errors.");
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed.`);
process.exit(failed.length || errors.length ? 1 : 0);
