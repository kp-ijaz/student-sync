// Admin ▸ Branding (owner request 2026-12-22): the name, logos, colours and fonts of the app are changed by the admin
// and show on every screen, the sign-in page and the home-screen manifest. Run: node puppeteer/branding.mjs
// Leaves the demo brand as it found it (the built-in one).
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, screenshot, signIn, users, viewports } from "./browser.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const sampleLogo = path.resolve(here, "../../../src/StudentSync.Web/wwwroot/images/brand/logo-light.png");
let failed = 0;
const check = (name, ok, detail = "") => { console.log(`${ok ? "PASS" : "FAIL"}  ${name}${ok || !detail ? "" : ` — ${detail}`}`); if (!ok) failed++; };
const problems = [];

const brandState = (page) => page.evaluate(() => {
  const css = getComputedStyle(document.documentElement);
  const logos = [...document.querySelectorAll(".brand-logo, .brand-mark")].filter((e) => e.tagName === "IMG" && e.offsetParent !== null);
  return {
    title: document.title,
    main: css.getPropertyValue("--ss-main").trim(),
    dark: css.getPropertyValue("--ss-dark").trim(),
    headFont: css.getPropertyValue("--font-head").trim(),
    logos: logos.length,
    broken: logos.filter((i) => !i.complete || i.naturalWidth === 0).map((i) => i.getAttribute("src")),
    wordmark: [...document.querySelectorAll(".brand-wordmark")].filter((e) => e.offsetParent !== null).map((e) => e.textContent.trim()),
    overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    themeColor: document.querySelector("meta[name=theme-color]")?.content,
  };
});

async function setInput(page, selector, value) {
  await page.$eval(selector, (e) => { e.focus(); e.select(); });
  await page.keyboard.press("Backspace");
  if (value) await page.keyboard.type(value);
  await page.keyboard.press("Tab");
  // The page is server-rendered over a live connection: give the change a moment to come back.
  await new Promise((r) => setTimeout(r, 250));
}

async function save(page) {
  await Promise.all([
    page.waitForNavigation({ waitUntil: "networkidle0" }),
    page.evaluate(() => [...document.querySelectorAll(".page-header button")].find((b) => b.textContent.trim() === "Save").click()),
  ]);
  await page.waitForSelector("#b-name");
}

const browser = await launch();
try {
  // ---- Sign-in page with the built-in brand, at every width ----
  for (const [name, vp] of Object.entries(viewports)) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, vp);
    await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
    await page.evaluate(() => document.fonts.ready);
    const s = await brandState(page);
    check(`login ${name}: title carries the brand name`, s.title === "Sign in · BellMates", s.title);
    check(`login ${name}: the logo is shown and loads`, s.logos >= 1 && s.broken.length === 0, JSON.stringify(s));
    check(`login ${name}: brand colours and font are applied`, s.dark === "#071F3C" && s.main === "#007E80" && s.headFont.includes("Poppins") && s.themeColor === "#071F3C", JSON.stringify(s));
    check(`login ${name}: no horizontal overflow`, s.overflow <= 0, `${s.overflow}px`);
    await screenshot(page, `branding-login-${vp.width}`);
    problems.push(...consoleErrors.map((e) => `login ${name}: ${e}`), ...failedRequests.map((e) => `login ${name}: ${e}`));
    await page.close();
  }

  // ---- The admin's screens ----
  for (const [name, vp] of [["desktop", viewports.desktop], ["mobile", viewports.mobile]]) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, vp);
    await signIn(page, users.admin);
    await page.evaluate(() => document.fonts.ready);
    await screenshot(page, `branding-admin-home-${vp.width}`);
    const home = await brandState(page);
    check(`admin home ${name}: no broken logo, no overflow`, home.broken.length === 0 && home.overflow <= 0, JSON.stringify(home));
    await page.goto(`${BASE_URL}/admin/branding`, { waitUntil: "networkidle0" });
    await page.waitForSelector("#b-name");
    await page.evaluate(() => document.fonts.ready);
    const s = await brandState(page);
    check(`branding ${name}: page opens with the built-in brand`, (await page.$eval("#b-name", (e) => e.value)) === "BellMates" && s.overflow <= 0, JSON.stringify(s));
    check(`branding ${name}: five picture slots and six colours`, (await page.$$(".brand-slot")).length === 5 && (await page.$$(".brand-colour")).length === 6);
    await screenshot(page, `branding-editor-${vp.width}`);
    problems.push(...consoleErrors.map((e) => `admin ${name}: ${e}`), ...failedRequests.map((e) => `admin ${name}: ${e}`));
    await page.close();
  }

  // ---- Change the brand, see it everywhere, put it back ----
  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
    await signIn(page, users.admin);
    await page.goto(`${BASE_URL}/admin/branding`, { waitUntil: "networkidle0" });
    await page.waitForSelector("#b-name");

    // A colour the app must refuse while choosing: pale text on white.
    await setInput(page, "#b-c-ink", "#9AD0D0");
    await page.waitForSelector(".brand-colours .error");
    check("a pale text colour is flagged before saving", (await page.$eval(".brand-colours .error", (e) => e.textContent)).includes("Too light"));
    await setInput(page, "#b-c-ink", "#3B0A45");

    await setInput(page, "#b-name", "Lantern Tutors");
    await setInput(page, "#b-short", "Lantern");
    await setInput(page, "#b-tag", "One lesson at a time.");
    await setInput(page, "#b-c-main", "#B4005A");
    await setInput(page, "#b-c-dark", "#2A0A33");
    await page.select("#b-fh", "Lexend");
    const upload = await page.$("#b-img-logoLight");
    await upload.uploadFile(sampleLogo);
    await page.waitForFunction(() => document.querySelector(".brand-slot .btn-ghost") !== null, { timeout: 15000 });
    await screenshot(page, "branding-editor-changed-1440");
    const preview = await page.$eval(".brand-preview", (e) => ({ main: e.style.getPropertyValue("--ss-main"), dark: e.style.getPropertyValue("--ss-dark"), name: e.querySelector(".brand-wordmark")?.textContent }));
    check("the preview follows the form before saving", preview.main === "#B4005A" && preview.dark === "#2A0A33" && preview.name === "Lantern Tutors", JSON.stringify(preview));

    await save(page);
    await page.evaluate(() => document.fonts.ready);
    let s = await brandState(page);
    check("after saving: title, colours and font changed on this page", s.title === "Branding · Lantern Tutors" && s.main === "#B4005A" && s.dark === "#2A0A33" && s.headFont.includes("Lexend"), JSON.stringify(s));
    check("after saving: the side menu shows the new name as text (no built-in logo under another name)", s.wordmark.includes("Lantern Tutors") && s.broken.length === 0, JSON.stringify(s));
    check("after saving: a confirmation is shown", (await page.$(".ok-panel")) !== null);
    await screenshot(page, "branding-saved-1440");

    const manifest = await page.evaluate(async () => (await fetch("/manifest.webmanifest")).json());
    check("home-screen manifest follows the brand", manifest.name === "Lantern Tutors" && manifest.short_name === "Lantern" && manifest.theme_color === "#2A0A33", JSON.stringify(manifest));
    const offline = await page.evaluate(async () => (await fetch("/offline.html")).text());
    check("offline page follows the brand", offline.includes("Offline · Lantern Tutors") && offline.includes("#B4005A"));

    // Signed out: the sign-in page carries the new brand, and the uploaded logo is public now that it is saved.
    const anon = await browser.createBrowserContext();
    const visitor = await anon.newPage();
    await visitor.setViewport(viewports.desktop);
    await visitor.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
    s = await brandState(visitor);
    check("sign-in page shows the new brand to visitors", s.title === "Sign in · Lantern Tutors" && s.main === "#B4005A" && s.wordmark.includes("Lantern Tutors"), JSON.stringify(s));
    check("sign-in page shows the new tagline", (await visitor.$eval(".auth-headline", (e) => e.textContent)) === "One lesson at a time.");
    await screenshot(visitor, "branding-login-changed-1440");
    await visitor.goto(`${BASE_URL}/admin/branding`, { waitUntil: "networkidle0" });
    check("a visitor cannot open the Branding page", visitor.url().includes("/login"), visitor.url());
    await anon.close();
    const logoSrc = await page.$eval(".brand-slot img", (e) => e.getAttribute("src"));
    const logoStatus = await page.evaluate(async (src) => (await fetch(src)).status, logoSrc);
    check("the uploaded logo is served from the site", logoSrc.startsWith("/brand/image/") && logoStatus === 200, `${logoSrc} ${logoStatus}`);

    // Put the built-in brand back.
    await setInput(page, "#b-name", "BellMates");
    await setInput(page, "#b-short", "BellMates");
    await setInput(page, "#b-tag", "Together till the last bell.");
    await page.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.includes("BellMates colours")).click());
    await page.evaluate(() => document.querySelector(".brand-slot .btn-ghost").click());
    await page.select("#b-fh", "Poppins");
    await save(page);
    s = await brandState(page);
    check("restored: built-in brand is back", s.title === "Branding · BellMates" && s.main === "#007E80" && s.dark === "#071F3C" && s.broken.length === 0 && s.wordmark.length === 0, JSON.stringify(s));
    const gone = await page.evaluate(async (src) => (await fetch(src, { cache: "no-store" })).status, logoSrc + "?again");
    console.log(`INFO  removed logo now answers HTTP ${gone} from the site (the site keeps a picture it has already served for a while)`);
    problems.push(...consoleErrors.map((e) => `change: ${e}`), ...failedRequests.map((e) => `change: ${e}`));
    await page.close();
  }

  // A teacher has no Branding page.
  {
    const { page } = await newPage(browser, viewports.desktop);
    await signIn(page, users.teacher);
    await page.goto(`${BASE_URL}/admin/branding`, { waitUntil: "networkidle0" });
    const text = await page.evaluate(() => document.body.innerText);
    check("a teacher cannot open the Branding page", !text.includes("Name and words") && (await page.$("#b-name")) === null, page.url());
    check("a teacher's menu has no Branding entry", !(await page.evaluate(() => [...document.querySelectorAll(".nav a")].some((a) => a.textContent.trim() === "Branding"))));
    await page.close();
  }

  // The public website's stylesheet turns on cross-page view transitions for every page; Chrome reports a skipped
  // transition (a reload in a headless tab) as an error although nothing is wrong on the page.
  const unexplained = problems.filter((p) => !p.includes("?again") && !p.includes("ViewTransition"));
  check("no console errors or failed requests", unexplained.length === 0, unexplained.join(" | "));
} finally { await browser.close(); }
process.exit(failed ? 1 : 0);
