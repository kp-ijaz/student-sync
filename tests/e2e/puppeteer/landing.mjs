// The public website's first impression (owner request 2026-12-30, landing page issues from the audit).
//   1. With no teachers chosen, "Teachers" is not in the menu or the sitemap; no headline count of one is shown.
//   2. Filled in: classes, opening hours and the fee line stand under the first button; "Teachers" is in the menu.
//   3. One label per form: "Request a callback" and "Book a free demo" (button, dialog heading and its submit).
//   4. Phones: the action bar appears once the first buttons scroll away and steps aside at the callback form.
//   5. The enquiry page behind the demo button says it books a free demo and has no "install the app" strip.
//   6. Admin ▸ Website lists what is still empty; "Start from a sample text" fills the privacy statement.
// The website and the enquiry form are put back as they were found.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/landing.mjs
// The web app keeps a published site for 30 seconds, so the run waits after each change.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
// This run rewrites and publishes the website, so it only ever runs against this machine.
for (const address of [API, BASE_URL]) {
  if (!["localhost", "127.0.0.1"].includes(new URL(address).hostname)) { console.error(`landing.mjs changes the website: refusing to run against ${address}`); process.exit(2); }
}
const axeSource = fs.readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../node_modules/axe-core/axe.min.js"), "utf8");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

const login = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: users.admin, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
const headers = { Authorization: `Bearer ${login.accessToken}`, "Content-Type": "application/json" };
async function call(method, address, body) {
  const r = await fetch(`${API}/api/v1/${address}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  if (!r.ok) throw new Error(`${method} ${address}: ${r.status} ${text.slice(0, 200)}`);
  return text ? JSON.parse(text) : null;
}
async function save(published, change) {
  const e = await call("GET", "institution/website");
  await call("PUT", "institution/website", { published, content: { ...e.content, ...change(e) }, rowVersion: e.rowVersion });
  await sleep(32000);
}

const before = await call("GET", "institution/website");
const formBefore = await call("GET", "marketing/enquiry-form");
const code = before.code;
const home = `${BASE_URL}/tuition/${code}`;
const browser = await launch();
const errors = [], failed = [];

async function read(page) {
  return page.evaluate(() => {
    const text = (el) => el.textContent.trim().replace(/\s+/g, " ");
    return {
      menu: [...new Set([...document.querySelectorAll(".site-header nav a, .site-header details a")].map((a) => text(a).replace(/\s*↗$/, "")))],
      under: [...document.querySelectorAll(".bm-boards li")].map(text),
      counts: [...document.querySelectorAll(".site-stats strong")].map(text),
      buttons: [...new Set([...document.querySelectorAll("a.btn, button.btn, .site-footer a")].map(text))],
      hero: document.querySelector(".bm-student")?.currentSrc.split("/").pop(),
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
    };
  });
}

try {
  await call("PUT", "marketing/enquiry-form", { enabled: true });

  // 1. Nothing chosen yet.
  await save(true, () => ({ teacherIds: [], phone: null, whatsApp: null, address: null, fees: null, openingHours: null, privacy: null }));
  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
    await page.goto(home, { waitUntil: "networkidle0" });
    const seen = await read(page);
    check("empty: Teachers is not in the menu", !seen.menu.includes("Teachers"), seen.menu.join(" | "));
    check("empty: no headline count of one or none", !seen.counts.some((c) => c === "0" || c === "1"), seen.counts.join(", "));
    const map = await (await fetch(`${BASE_URL}/sitemap.xml`)).text();
    check("empty: the sitemap leaves the teachers page out", !map.includes(`/tuition/${code}/teachers<`));
    errors.push(...consoleErrors); failed.push(...failedRequests);
    await page.close();
  }

  // 2 to 5. Filled in.
  await save(true, (e) => ({ teacherIds: e.teachers.filter((t) => t.subjectCount > 0).slice(0, 2).map((t) => t.id),
    fees: "From 400 an hour, paid as hour packages", openingHours: "Classes 6 am to 10 pm, every day" }));
  for (const [name, viewport] of [["mobile", viewports.mobile], ["desktop", viewports.desktop]]) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewport);
    await page.goto(home, { waitUntil: "networkidle0" });
    const seen = await read(page);
    check(`${name}: Teachers and Classes are in the menu`, seen.menu.includes("Teachers") && seen.menu.includes("Classes"), seen.menu.join(" | "));
    check(`${name}: hours and fees stand under the first button`, seen.under.includes("Classes 6 am to 10 pm, every day") && seen.under.includes("From 400 an hour, paid as hour packages"), seen.under.join(" | "));
    check(`${name}: one label per form`, seen.buttons.includes("Request a callback") && seen.buttons.includes("Book a free demo")
      && !seen.buttons.some((b) => /Request a call$|Book my free class|free demo class/.test(b)), seen.buttons.join(" | "));
    check(`${name}: no sideways scrolling`, !seen.overflow);
    if (name === "mobile") check("mobile: the small hero picture is fetched", seen.hero === "online-lesson-640.webp", seen.hero);
    await page.evaluate(axeSource);
    const violations = await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }).then((r) => r.violations.map((v) => `${v.id}: ${v.nodes[0].target.join(" ")}`)));
    check(`${name}: no accessibility findings on the home page`, violations.length === 0, violations.join("; "));
    await screenshot(page, `landing-${name}`);

    if (name === "mobile") {
      const bar = () => page.evaluate(() => { const b = document.querySelector("[data-bm-stick]"); return !!b && getComputedStyle(b).display !== "none"; });
      check("mobile: the action bar is away while the first buttons show", !(await bar()));
      await page.evaluate(() => scrollTo(0, 1800)); await sleep(500);
      check("mobile: the action bar appears once they scroll away", await bar());
      const place = await page.evaluate(() => { const r = document.querySelector("[data-bm-stick]").getBoundingClientRect(); return Math.round(innerHeight - r.bottom); });
      check("mobile: the bar sits at the bottom of the screen", Math.abs(place) <= 1, `${place}px from the bottom`);
      await page.evaluate(axeSource);
      const withBar = await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }).then((r) => r.violations.map((v) => `${v.id}: ${v.nodes[0].target.join(" ")}`)));
      check("mobile: no accessibility findings with the bar showing", withBar.length === 0, withBar.join("; "));
      await screenshot(page, "landing-mobile-bar");
      await page.evaluate(() => document.querySelector("#callback-form").scrollIntoView()); await sleep(2500); // the page scrolls smoothly
      check("mobile: the action bar steps aside at the callback form", !(await bar()));
      await page.evaluate(() => scrollTo(0, 1800)); await sleep(2500);
      await page.click("[data-bm-stick] [data-bm-demo]"); await sleep(400);
    } else {
      await page.click(".bm-home .site-actions [data-bm-demo]"); await sleep(400);
    }
    const dialog = await page.evaluate(() => { const d = document.querySelector("#bm-demo"); return d?.open ? `${d.querySelector("h2").textContent} / ${d.querySelector("button[type=submit]").textContent.trim().replace(/\s*↗/, "")}` : "closed"; });
    check(`${name}: the demo button opens a form that says so`, dialog === "Book a free demo / Book a free demo", dialog);

    await page.goto(`${BASE_URL}/enquire/${code}?demo=1`, { waitUntil: "networkidle0" });
    const form = await page.evaluate(() => ({ title: document.title, h1: document.querySelector("h1")?.textContent, button: document.querySelector("button[type=submit]")?.textContent,
      topic: document.querySelector("input[name=topic]")?.value, install: !!document.querySelector("ss-install-banner") }));
    check(`${name}: the enquiry page behind it books a free demo`, form.h1 === "Book a free demo" && form.button === "Book a free demo" && form.topic === "Free demo" && form.title.startsWith("Book a free demo"), JSON.stringify(form));
    check(`${name}: no install strip on the public form`, !form.install);
    errors.push(...consoleErrors); failed.push(...failedRequests);
    await page.close();
  }

  // 6. The admin's list of what is still empty.
  {
    const { page, consoleErrors } = await newPage(browser, viewports.mobile);
    await signIn(page, users.admin);
    await page.goto(`${BASE_URL}/admin/website`, { waitUntil: "networkidle0" });
    await page.waitForSelector(".site-missing", { timeout: 20000 });
    const list = await page.evaluate(() => [...document.querySelectorAll(".site-missing li strong")].map((x) => x.textContent));
    check("admin: the list names what is still empty", list.some((x) => x.includes("phone")) && list.some((x) => x.includes("privacy")) && !list.some((x) => x.includes("costs")), list.join(" | "));
    await page.evaluate(() => [...document.querySelectorAll(".link-btn")].find((b) => b.textContent.includes("sample text")).click());
    await sleep(600);
    const sample = await page.$eval("#w-pr", (t) => t.value);
    check("admin: the sample privacy text is filled in, not saved", sample.includes("What we collect") && (await call("GET", "institution/website")).content.privacy == null);
    await screenshot(page, "landing-admin-list");
    errors.push(...consoleErrors);
    await page.close();
  }
  // The site's own files (pictures, styles, scripts served by the web app) must all load. Uploaded photos come from
  // the API's file store, which a development machine may not have, and web fonts need the internet.
  const missing = failed.filter((f) => f.includes(` ${BASE_URL}/`));
  check("every picture, style and script of the site loads", missing.length === 0, [...new Set(missing.map((m) => m.slice(0, 150)))].slice(0, 6).join(" | "));
  const real = errors.filter((e) => !/Failed to load resource/.test(e));
  check("no console errors", real.length === 0, real.slice(0, 3).join(" | "));
} finally {
  // Each step on its own, so one that fails does not leave the others undone.
  try {
    const now = await call("GET", "institution/website");
    await call("PUT", "institution/website", { published: before.published, content: before.content, rowVersion: now.rowVersion });
  } catch (e) { console.error(`COULD NOT PUT THE WEBSITE BACK: ${e.message}`); process.exitCode = 1; }
  try { await call("PUT", "marketing/enquiry-form", { enabled: formBefore.enabled }); }
  catch (e) { console.error(`COULD NOT PUT THE ENQUIRY FORM BACK: ${e.message}`); process.exitCode = 1; }
  await browser.close().catch(() => {});
}

const lost = results.filter((r) => !r.ok);
console.log(`\n${results.length - lost.length}/${results.length} checks passed`);
process.exit(lost.length || process.exitCode ? 1 : 0);
