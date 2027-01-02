// The Content-Security-Policy of the web app (security check 2027-01-02): scripts run only from the site itself and the
// maths library's CDN, whose files carry integrity hashes. This walks the main pages of each role and the public pages
// and fails if the browser refused anything, so a new inline script or an unlisted script source is noticed here and
// not by a person on the live site. It also checks that the maths renderer still loads, that an injected inline script
// does not run, and that the "Print or save as PDF" button still prints.
// Needs the API and web running with the demo data. Changes nothing. Run: node puppeteer/security-policy.mjs
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot } from "./browser.mjs";

const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
const refused = (errors) => errors.filter((e) => /Content Security Policy|Refused to|integrity|blocked/i.test(e));

const pages = {
  admin: ["/admin", "/admin/students", "/admin/teachers", "/admin/fees", "/admin/finance", "/admin/website", "/admin/branding", "/admin/settings",
    "/sessions", "/timetable", "/marketing/leads", "/hr", "/hr/commissions", "/questions", "/exams", "/library", "/messages", "/notifications", "/profile", "/play/manage"],
  teacher: ["/teacher", "/teacher/students", "/sessions", "/timetable", "/assignments", "/doubts", "/questions", "/videos", "/messages", "/leave", "/profile"],
  student: ["/student", "/timetable", "/assignments", "/exams", "/doubts", "/library", "/play", "/play/brain", "/play/sudoku", "/play/chess", "/progress", "/messages", "/profile"],
};

const browser = await launch();
try {
  // Public pages, signed out.
  {
    const { page, consoleErrors } = await newPage(browser, viewports.mobile);
    const response = await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
    const policy = response.headers()["content-security-policy"] ?? "";
    check("The sign-in page sends a policy for scripts", /script-src 'self'/.test(policy) && /'nonce-/.test(policy) && /object-src 'none'/.test(policy), policy.slice(0, 90));
    for (const path of ["/enquire/horizon-demo", "/not-found", "/offline.html"]) await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
    check("Public pages: nothing refused by the browser", refused(consoleErrors).length === 0, refused(consoleErrors).slice(0, 2).join(" | "));
    // The offline page lists saved notes and its button works, with its script in a file of its own.
    await page.goto(`${BASE_URL}/offline.html`, { waitUntil: "networkidle0" });
    check("The offline page's script ran", (await page.$eval("#notes", (n) => n.innerText)).includes("No notes saved"));
    // A script written into the page (what an injection would do) does not run.
    await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
    const ran = await page.evaluate(() => {
      const s = document.createElement("script");
      s.textContent = "window.__injected = true";
      document.body.appendChild(s);
      const d = document.createElement("div");
      d.innerHTML = '<img src="x" onerror="window.__injectedAttr = true">';
      document.body.appendChild(d);
      return new Promise((r) => setTimeout(() => r(Boolean(window.__injected || window.__injectedAttr)), 400));
    });
    check("An injected inline script does not run", ran === false);
    await page.close();
  }

  for (const [role, paths] of Object.entries(pages)) {
    // Each role in a browser of its own (its own cookies).
    const context = await browser.createBrowserContext();
    const { page, consoleErrors } = await newPage(context, role === "student" ? viewports.mobile : viewports.desktop);
    await signIn(page, users[role]);
    let opened = 0;
    for (const path of paths) {
      const r = await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
      if (r && r.status() < 400) opened++;
    }
    check(`${role}: ${opened} of ${paths.length} pages opened`, opened === paths.length);
    check(`${role}: nothing refused by the browser`, refused(consoleErrors).length === 0, refused(consoleErrors).slice(0, 2).join(" | "));
    check(`${role}: the page is live (Blazor connected)`, await page.evaluate(() => Boolean(window.Blazor)));
    check(`${role}: the maths renderer loaded with its integrity hash`, await page.evaluate(() => typeof window.katex === "object" && typeof window.renderMathInElement === "function"));
    if (role === "admin") await screenshot(page, "security-policy-admin");
    await context.close();
  }

  // "Print or save as PDF" works without an inline handler: a receipt-like button calls window.print once.
  {
    const context = await browser.createBrowserContext();
    const { page } = await newPage(context, viewports.desktop);
    await signIn(page, users.admin);
    const printed = await page.evaluate(() => {
      let calls = 0;
      window.print = () => { calls++; };
      const b = document.createElement("button");
      b.setAttribute("data-print", "");
      document.body.appendChild(b);
      b.click();
      return calls;
    });
    check("The print button prints", printed === 1, `${printed} call(s)`);
    await context.close();
  }
} finally {
  await browser.close();
}

const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed} of ${results.length} checks passed`);
process.exit(failed ? 1 : 0);
