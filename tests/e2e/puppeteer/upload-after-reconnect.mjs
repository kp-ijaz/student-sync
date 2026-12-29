// A file chosen while the connection was down must not be lost (owner report 2026-12-29: on a phone the file picker
// puts the browser in the background, the live connection drops, and the form then said "Choose a file" with the file
// plainly chosen). On a class page ▸ Materials ▸ Add material: drops the connection, chooses the file, lets the page
// reconnect and adds it; then the ordinary case (connection up) still adds the file exactly once. Every small file
// input in the app is the same FilePicker component (videos and recordings upload directly: video-upload.mjs).
// Removes the materials it added.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/upload-after-reconnect.mjs
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { BASE_URL, launch, newPage, signIn, users, viewports, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const login = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: users.privateTeacher, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
const auth = { Authorization: `Bearer ${login.accessToken}` };
const from = new Date(Date.now() - 30 * 86400000).toISOString();
const sessions = await (await fetch(`${API}/api/v1/sessions?fromUtc=${encodeURIComponent(from)}&limit=50`, { headers: auth })).json();
const sessionId = sessions.find((s) => s.status !== "Cancelled")?.id;
if (!sessionId) throw new Error("No class found for the demo teacher.");
const mine = async (title) => ((await (await fetch(`${API}/api/v1/sessions/${sessionId}/materials`, { headers: auth })).json()).items ?? []).filter((m) => m.title === title);

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

const dir = fs.mkdtempSync(path.join(os.tmpdir(), "ss-upload-"));
const file = path.join(dir, "notes.pdf");
fs.writeFileSync(file, "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

const browser = await launch();
const errors = [];
try {
  const { page } = await newPage(browser, viewports.mobile);
  // Keep hold of the live connection so the test can drop it the way a backgrounded phone does.
  await page.evaluateOnNewDocument(() => {
    const Native = window.WebSocket;
    window.__sockets = [];
    window.WebSocket = class extends Native { constructor(...a) { super(...a); window.__sockets.push(this); } };
  });
  page.on("pageerror", (e) => errors.push(String(e)));
  await signIn(page, users.privateTeacher);

  const openForm = async (title) => {
    await page.goto(`${BASE_URL}/sessions/${sessionId}`, { waitUntil: "networkidle0" });
    await sleep(1200);
    await page.evaluate(() => [...document.querySelectorAll("[role=tab], .tabs button, .tabs a")].find((x) => /Materials/.test(x.textContent)).click());
    await sleep(1200);
    await page.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.includes("Add material")).click());
    await page.waitForSelector("#mt");
    await page.evaluate(() => [...document.querySelectorAll(".modal button")].find((b) => b.textContent.trim() === "File upload").click());
    await page.waitForSelector("#mf");
    await page.type("#mt", title);
    await page.keyboard.press("Tab");
    await sleep(400);
  };
  const toast = async () => { await sleep(2500); return page.evaluate(() => [...document.querySelectorAll(".toast")].map((t) => t.textContent.replace(/\s+/g, " ").trim()).join(" | ")); };
  const save = () => page.evaluate(() => [...document.querySelectorAll(".modal button")].find((b) => b.textContent.trim() === "Add").click());

  const lost = `Reconnect ${Date.now().toString(36)}`, plain = `Connected ${Date.now().toString(36)}`;
  await openForm(lost);
  const dropped = await page.evaluate(() => { const open = window.__sockets.filter((s) => s.readyState === 1); open.forEach((s) => s.close()); return open.length; });
  check("the live connection was dropped", dropped > 0, `${dropped} socket(s)`);
  await (await page.$("#mf")).uploadFile(file); // chosen while disconnected
  await page.waitForFunction(() => window.__sockets.some((s) => s.readyState === 1), { timeout: 30000 });
  await sleep(4000);
  await save();
  const said = await toast();
  check("a file chosen while disconnected is not lost", !/Choose a file/i.test(said), said || "(no message)");
  check("the file was added", /Material added/i.test(said), said || "(no message)");
  check("it was added once", (await mine(lost)).length === 1, `${(await mine(lost)).length} material(s)`);

  // The ordinary case: connection up, nothing is sent twice.
  await openForm(plain);
  await (await page.$("#mf")).uploadFile(file);
  await sleep(2500);
  await save();
  const saidPlain = await toast();
  check("with the connection up the file is added", /Material added/i.test(saidPlain), saidPlain || "(no message)");
  check("and only once", (await mine(plain)).length === 1, `${(await mine(plain)).length} material(s)`);
  for (const m of [...await mine(lost), ...await mine(plain)]) await fetch(`${API}/api/v1/materials/${m.id}`, { method: "DELETE", headers: auth });
} finally {
  await browser.close();
  fs.rmSync(dir, { recursive: true, force: true });
}
check("no page errors", errors.filter((e) => !/Connected' State/.test(e)).length === 0, errors.join(" ; "));
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed.`);
process.exit(failed ? 1 : 0);
