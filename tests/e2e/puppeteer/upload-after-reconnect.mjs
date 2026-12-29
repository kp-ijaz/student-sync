// A file chosen while the connection was down must not be lost (owner report 2026-12-29: on a phone the file picker
// puts the browser in the background, the live connection drops, and the form then said "Choose a video file" with
// the file plainly chosen). Drops the connection, chooses the file, lets the page reconnect and uploads:
// on Videos ▸ Add video; then the ordinary case (connection up) still uploads the file exactly once. Every file input
// in the app is the same FilePicker component. Removes the videos it added.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/upload-after-reconnect.mjs
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { BASE_URL, launch, newPage, signIn, users, viewports, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const login = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: users.privateTeacher, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
const auth = { Authorization: `Bearer ${login.accessToken}` };
const mine = async (title) => ((await (await fetch(`${API}/api/v1/videos?search=${encodeURIComponent(title)}&pageSize=50`, { headers: auth })).json()).items ?? []).filter((v) => v.title === title);

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

// A tiny file with an MP4 header: enough for the form; the server decides whether it is a real video.
const dir = fs.mkdtempSync(path.join(os.tmpdir(), "ss-upload-"));
const video = path.join(dir, "lesson.mp4");
fs.writeFileSync(video, Buffer.concat([Buffer.from([0, 0, 0, 0x18]), Buffer.from("ftypmp42"), Buffer.alloc(2048)]));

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
  await page.goto(`${BASE_URL}/videos`, { waitUntil: "networkidle0" });
  await sleep(1500);

  const openForm = async (title) => {
    await page.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.includes("Add video")).click());
    await page.waitForSelector("#vf");
    const value = await page.$eval("#vs", (s) => [...s.options].find((o) => o.value)?.value);
    await page.select("#vs", value);
    await page.type("#vt", title);
    await page.keyboard.press("Tab");
    await sleep(400);
  };
  const toast = async () => { await sleep(2500); return page.evaluate(() => [...document.querySelectorAll(".toast")].map((t) => t.textContent.replace(/\s+/g, " ").trim()).join(" | ")); };
  const save = () => page.evaluate(() => [...document.querySelectorAll(".modal button, dialog button, button")].find((b) => b.textContent.trim() === "Upload video").click());

  const lost = `Reconnect ${Date.now().toString(36)}`, plain = `Connected ${Date.now().toString(36)}`;
  await openForm(lost);
  const dropped = await page.evaluate(() => { const open = window.__sockets.filter((s) => s.readyState === 1); open.forEach((s) => s.close()); return open.length; });
  check("the live connection was dropped", dropped > 0, `${dropped} socket(s)`);
  const input = await page.$("#vf");
  await input.uploadFile(video); // chosen while disconnected
  await page.waitForFunction(() => window.__sockets.some((s) => s.readyState === 1), { timeout: 30000 });
  await sleep(4000);
  await save();
  const said = await toast();
  check("a file chosen while disconnected is not lost", !/Choose a video file/i.test(said), said || "(no message)");
  check("the upload went through", /Video uploaded/i.test(said), said || "(no message)");
  check("it was uploaded once", (await mine(lost)).length === 1, `${(await mine(lost)).length} video(s)`);

  // The ordinary case: connection up, nothing is sent twice.
  await page.reload({ waitUntil: "networkidle0" });
  await sleep(1500);
  await openForm(plain);
  await (await page.$("#vf")).uploadFile(video);
  await sleep(2500);
  await save();
  const saidPlain = await toast();
  check("with the connection up the video uploads", /Video uploaded/i.test(saidPlain), saidPlain || "(no message)");
  check("and only once", (await mine(plain)).length === 1, `${(await mine(plain)).length} video(s)`);
  for (const v of [...await mine(lost), ...await mine(plain)]) await fetch(`${API}/api/v1/videos/${v.id}`, { method: "DELETE", headers: auth });
} finally {
  await browser.close();
  fs.rmSync(dir, { recursive: true, force: true });
}
check("no page errors", errors.length === 0, errors.join(" ; "));
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed.`);
process.exit(failed ? 1 : 0);
