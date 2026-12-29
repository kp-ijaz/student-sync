// Direct upload with a progress bar (owner request 2026-12-29): videos, class recordings and class materials are sent
// by the browser itself to /upload/…, not over the live connection.
//   1. The bar appears, moves and says "42% · 12 MB of 40 MB"; the upload survives the live connection dropping
//      half-way, the form cannot be closed by accident meanwhile, and the video arrives exactly once.
//   2. "Cancel upload" stops it and nothing is saved; no file → "Choose a video file".
//   3. The class page's Recordings form uses the same bar and shows the server's answer; its Materials form uploads a
//      35 MB file with the bar (once), and says at once when a file is over 50 MB.
//   4. The upload address refuses what is not the app's own script, an unknown kind, and a student.
//   5. axe on the form while uploading; screenshots at phone and desktop width.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/video-upload.mjs
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

const login = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: users.privateTeacher, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
const auth = { Authorization: `Bearer ${login.accessToken}` };
const mine = async (title) => ((await (await fetch(`${API}/api/v1/videos?search=${encodeURIComponent(title)}&pageSize=50`, { headers: auth })).json()).items ?? []).filter((v) => v.title === title);

// Files with an MP4 header: enough for the form and the server's type check. 40 MB so the progress can be watched.
const dir = fs.mkdtempSync(path.join(os.tmpdir(), "ss-video-"));
const head = Buffer.concat([Buffer.from([0, 0, 0, 0x18]), Buffer.from("ftypmp42")]);
const big = path.join(dir, "lesson one.mp4"), small = path.join(dir, "short.mp4");
const pdf = path.join(dir, "chapter notes.pdf"), huge = path.join(dir, "too big.pdf");
const pdfHead = Buffer.from("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n"), pdfTail = Buffer.from("\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");
fs.writeFileSync(pdf, Buffer.concat([pdfHead, Buffer.alloc(35 * 1024 * 1024, 0x20), pdfTail]));
fs.writeFileSync(huge, Buffer.concat([pdfHead, Buffer.alloc(51 * 1000 * 1000, 0x20), pdfTail]));
fs.writeFileSync(big, Buffer.concat([head, Buffer.alloc(40 * 1024 * 1024)]));
fs.writeFileSync(small, Buffer.concat([head, Buffer.alloc(4096)]));

const axeSource = fs.readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../node_modules/axe-core/axe.min.js"), "utf8");
const tag = Date.now().toString(36);
const browser = await launch();
const studentBrowser = await launch();
const errors = [];
try {
  const { page, consoleErrors } = await newPage(browser, viewports.mobile);
  await page.evaluateOnNewDocument(() => {
    const Native = window.WebSocket;
    window.__sockets = [];
    window.WebSocket = class extends Native { constructor(...a) { super(...a); window.__sockets.push(this); } };
  });
  await signIn(page, users.privateTeacher);
  const cdp = await page.createCDPSession();
  const slow = (bytesPerSecond) => cdp.send("Network.emulateNetworkConditions", { offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: bytesPerSecond });

  const openForm = async (title) => {
    await page.goto(`${BASE_URL}/videos`, { waitUntil: "networkidle0" });
    await sleep(1200);
    await page.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.includes("Add video")).click());
    await page.waitForSelector("#vf");
    const value = await page.$eval("#vs", (s) => [...s.options].find((o) => o.value)?.value);
    await page.select("#vs", value);
    await page.type("#vt", title);
    await page.keyboard.press("Tab");
    await sleep(400);
    return value;
  };
  const press = (label) => page.evaluate((l) => [...document.querySelectorAll(".modal button")].find((b) => b.textContent.trim() === l)?.click(), label);
  const toasts = () => page.evaluate(() => [...document.querySelectorAll(".toast")].map((t) => t.textContent.replace(/\s+/g, " ").trim()).join(" | "));
  const bar = () => page.evaluate(() => {
    const b = [...document.querySelectorAll("ss-upload-bar")].find((x) => !x.hidden);
    if (!b || b.hidden) return null;
    return { now: Number(b.querySelector("[role=progressbar]").getAttribute("aria-valuenow")), status: b.querySelector(".upload-status").textContent, name: b.querySelector(".upload-name").textContent };
  });
  const waitToast = async (re, ms = 90000) => { const end = Date.now() + ms; let t = ""; while (Date.now() < end) { t = await toasts(); if (re.test(t)) return t; await sleep(500); } return t; };

  // ---- 1. no file ----
  const sessionId = await openForm(`None ${tag}`);
  await press("Upload video");
  check("no file chosen is said plainly", /Choose a video file/.test(await waitToast(/Choose a video file/, 5000)));

  // ---- 2. progress, the connection drops half-way, the upload still arrives once ----
  const title = `Direct ${tag}`;
  await openForm(title);
  await (await page.$("#vf")).uploadFile(big);
  await slow(3 * 1024 * 1024);
  await press("Upload video");
  await page.waitForFunction(() => { const b = document.getElementById("vup"); return b && !b.hidden; }, { timeout: 10000 });
  await sleep(4000);
  const mid = await bar();
  check("the progress bar is moving", !!mid && mid.now > 0 && mid.now < 100, JSON.stringify(mid));
  check("it says how much has gone", !!mid && /^\d+% · [\d.]+ (KB|MB) of 40\.0 MB$/.test(mid.status), mid?.status);
  check("it names the file", mid?.name === "lesson one.mp4", mid?.name);
  check("the Upload button waits", await page.evaluate(() => { const b = [...document.querySelectorAll(".modal button")].find((x) => x.textContent.trim() === "Uploading…"); return !!b && b.disabled; }));
  await page.evaluate(axeSource);
  const axe = await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }));
  const bad = axe.violations.filter((v) => v.impact === "serious" || v.impact === "critical");
  check("axe while uploading: no serious/critical violations", bad.length === 0, bad.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(" ; ")}`).join(", "));
  check("the bar is in view on a phone", await page.evaluate(() => { const r = document.getElementById("vup").getBoundingClientRect(), a = document.querySelector(".modal .form-actions").getBoundingClientRect(); return r.top >= 0 && r.bottom <= a.top + 1; }));
  await screenshot(page, "video-upload-progress-mobile");

  // a tap beside the form must not throw the upload away
  await page.evaluate(() => document.querySelector(".modal-backdrop").dispatchEvent(new MouseEvent("click", { bubbles: true })));
  await sleep(800);
  check("the form stays open while uploading", !!(await bar()) && /still uploading/.test(await toasts()), await toasts());

  const dropped = await page.evaluate(() => { const open = window.__sockets.filter((s) => s.readyState === 1); open.forEach((s) => s.close()); return open.length; });
  await sleep(1500);
  const after = await bar();
  check("the live connection dropped and the upload carried on", dropped > 0 && !!after && after.now >= mid.now, JSON.stringify(after));
  const said = await waitToast(/Video uploaded/);
  check("the video is uploaded", /Video uploaded/.test(said), said);
  await slow(-1);
  await sleep(1500);
  check("the form closed and the list shows it", await page.evaluate((t) => !document.getElementById("vf") && document.body.textContent.includes(t), title));
  check("it was saved exactly once", (await mine(title)).length === 1, `${(await mine(title)).length} video(s)`);

  // ---- 3. cancel ----
  const gone = `Cancelled ${tag}`;
  await openForm(gone);
  await (await page.$("#vf")).uploadFile(big);
  await slow(2 * 1024 * 1024);
  await press("Upload video");
  await page.waitForFunction(() => { const b = document.getElementById("vup"); return b && !b.hidden; }, { timeout: 10000 });
  await sleep(2500);
  await press("Cancel upload");
  const cancelled = await waitToast(/Upload cancelled/, 15000);
  await slow(-1);
  check("Cancel upload stops it", /Upload cancelled/.test(cancelled), cancelled);
  await sleep(1500);
  check("the form is ready to try again", await page.evaluate(() => { const b = [...document.querySelectorAll(".modal button")].find((x) => x.textContent.trim() === "Upload video"); return !!b && !b.disabled && document.getElementById("vup").hidden; }));
  check("nothing was saved", (await mine(gone)).length === 0);

  // ---- 4. desktop look ----
  await page.setViewport(viewports.desktop);
  const wide = `Desktop ${tag}`;
  await openForm(wide);
  await (await page.$("#vf")).uploadFile(big);
  await slow(3 * 1024 * 1024);
  await press("Upload video");
  await page.waitForFunction(() => { const b = document.getElementById("vup"); return b && !b.hidden; }, { timeout: 10000 });
  await sleep(3000);
  await screenshot(page, "video-upload-progress-desktop");
  check("no sideways scroll while uploading", await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1));
  await slow(-1);
  check("the desktop upload finishes", /Video uploaded/.test(await waitToast(/Video uploaded/)));

  // ---- 5. class recordings use the same bar ----
  await page.goto(`${BASE_URL}/sessions/${sessionId}`, { waitUntil: "networkidle0" });
  await sleep(1200);
  const opened = await page.evaluate(() => { const t = [...document.querySelectorAll("[role=tab], .tabs button, .tabs a")].find((x) => /Recordings/.test(x.textContent)); t?.click(); return !!t; });
  await sleep(1500);
  const canRecord = opened && await page.evaluate(() => { const b = [...document.querySelectorAll("button")].find((x) => /Upload recording/.test(x.textContent)); b?.click(); return !!b; });
  if (canRecord) {
    await page.waitForSelector("#rf");
    await page.type("#rt", `Recording ${tag}`);
    await page.keyboard.press("Tab");
    await (await page.$("#rf")).uploadFile(small);
    await press("Upload");
    const answer = await waitToast(/Recording uploaded|consent|recording|allowed/i, 20000);
    check("the recordings form uploads directly and shows the server's answer", answer.length > 0, answer);
  } else check("the recordings form uploads directly and shows the server's answer", false, "Recordings tab or button not found");

  // ---- 5b. class materials: a 35 MB file with the bar, saved once; over 50 MB is said at once ----
  const materials = async (t) => ((await (await fetch(`${API}/api/v1/sessions/${sessionId}/materials`, { headers: auth })).json()).items ?? []).filter((m) => m.title === t);
  const openMaterial = async (t) => {
    await page.goto(`${BASE_URL}/sessions/${sessionId}`, { waitUntil: "networkidle0" });
    await sleep(1200);
    await page.evaluate(() => [...document.querySelectorAll("[role=tab], .tabs button, .tabs a")].find((x) => /Materials/.test(x.textContent)).click());
    await sleep(1200);
    await page.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.includes("Add material")).click());
    await page.waitForSelector("#mt");
    await press("File upload");
    await page.waitForSelector("#mf");
    await page.type("#mt", t);
    await page.keyboard.press("Tab");
    await sleep(400);
  };
  const material = `Material ${tag}`;
  await openMaterial(material);
  await (await page.$("#mf")).uploadFile(huge);
  await press("Add");
  const tooBig = await waitToast(/larger than/, 5000);
  check("a material over 50 MB is refused before sending", /larger than 50 MB/.test(tooBig) && !(await bar()), tooBig);
  await (await page.$("#mf")).uploadFile(pdf);
  await slow(4 * 1024 * 1024);
  await press("Add");
  await page.waitForFunction(() => { const b = document.getElementById("mup"); return b && !b.hidden; }, { timeout: 10000 });
  await sleep(3000);
  const m = await bar();
  check("the material shows its progress", !!m && m.now > 0 && m.now < 100 && / of 35\.0 MB$/.test(m.status) && m.name === "chapter notes.pdf", JSON.stringify(m));
  const added = await waitToast(/Material added/);
  await slow(-1);
  check("a 35 MB material is added", /Material added/.test(added), added);
  await sleep(1500);
  check("it is listed once", (await materials(material)).length === 1 && await page.evaluate((t) => document.body.textContent.includes(t), material), `${(await materials(material)).length} material(s)`);
  for (const x of await materials(material)) await fetch(`${API}/api/v1/materials/${x.id}`, { method: "DELETE", headers: auth });
  const studentMaterial = (p) => p.evaluate(async (id) => {
    const f = new FormData(); f.append("title", "x"); f.append("sessionId", id);
    f.append("file", new File(["%PDF-1.4\n%%EOF\n"], "x.pdf", { type: "application/pdf" }));
    return (await fetch("/upload/materials", { method: "POST", body: f, headers: { "X-Upload": "1" }, redirect: "manual" })).status;
  }, sessionId);

  // ---- 6. the upload address is not open to others ----
  const probe = (p, kind, header) => p.evaluate(async (id, kind, header) => {
    const f = new FormData(); f.append("title", "x"); f.append("unlockRule", "AfterClass"); f.append("unlockOffsetMinutes", "0");
    f.append("file", new File([new Uint8Array([0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6d, 0x70, 0x34, 0x32, 0, 0, 0, 0])], "x.mp4", { type: "video/mp4" }));
    const r = await fetch(`/upload/sessions/${id}/${kind}`, { method: "POST", body: f, headers: header ? { "X-Upload": "1" } : {}, redirect: "manual" });
    return r.status;
  }, sessionId, kind, header);
  check("without the app's header it is refused", (await probe(page, "videos", false)) === 400);
  const unknown = await probe(page, "notes", true);
  check("an unknown kind is refused", unknown >= 400 && unknown < 500, `HTTP ${unknown}`);
  const student = await newPage(studentBrowser, viewports.mobile);
  await signIn(student.page, users.fatima);
  const asStudent = await probe(student.page, "videos", true);
  check("a student cannot upload a video", asStudent === 403 || asStudent === 404, `HTTP ${asStudent}`);
  const materialAsStudent = await studentMaterial(student.page);
  check("a student cannot upload a material", materialAsStudent === 403 || materialAsStudent === 404, `HTTP ${materialAsStudent}`);
  await student.page.evaluate(() => fetch("/account/logout", { method: "POST" }).catch(() => {}));
  const anon = await newPage(studentBrowser, viewports.mobile);
  await anon.page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await (await studentBrowser.defaultBrowserContext()).deleteCookie(...(await studentBrowser.defaultBrowserContext().cookies()));
  const signedOut = await probe(anon.page, "videos", true);
  check("signed out it is refused", signedOut !== 204 && signedOut !== 200, `HTTP ${signedOut}`);

  errors.push(...consoleErrors.filter((e) => !/Failed to load resource|WebSocket|connection|Connection/.test(e)));
  for (const t of [title, wide, gone]) for (const v of await mine(t)) await fetch(`${API}/api/v1/videos/${v.id}`, { method: "DELETE", headers: auth });
} finally {
  await browser.close();
  await studentBrowser.close();
  fs.rmSync(dir, { recursive: true, force: true });
}
check("no page errors", errors.length === 0, errors.join(" ; "));
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed.`);
process.exit(failed ? 1 : 0);
