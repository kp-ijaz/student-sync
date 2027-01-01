// A sign-in form that is no longer fresh must never end in "server error" (seen on the live site 2027-01-01):
//   1. The form was open so long that the browser lost its security cookie: the person gets a fresh form and is told
//      to sign in again, and that second try works.
//   2. Two tabs show the sign-in form; signing in on the first and then sending the second lands on the home page.
//   3. The sign-in address opened while signed in goes to the home page.
// Needs the API and web running with the demo data. Changes nothing. Run: node puppeteer/sign-in-form.mjs
import { BASE_URL, launch, newPage, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
const fill = async (page) => { await page.type("#email", users.admin); await page.type("#password", demoPassword()); };
const send = (page) => Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click("button[type=submit]")]);
const words = (page) => page.evaluate(() => document.body.innerText);

const browser = await launch();
try {
  // 1. The security cookie is gone by the time the form is sent.
  const { page } = await newPage(browser, viewports.mobile);
  await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await fill(page);
  await page.deleteCookie(...(await page.cookies()));
  await send(page);
  let text = await words(page);
  check("A stale form comes back as the sign-in page", new URL(page.url()).pathname === "/login", page.url());
  check("It says to sign in again", text.includes("Please sign in again"));
  check("No error page", !/server error|went wrong|Not found/i.test(text));
  check("No sideways scroll on a phone", await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1));
  await screenshot(page, "sign-in-form-expired-mobile");
  await fill(page);
  await send(page);
  check("The second try signs in", new URL(page.url()).pathname === "/admin", page.url());

  // 2. A second tab still shows the form from before signing in.
  await page.deleteCookie(...(await page.cookies())); // signed out
  await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  const second = await browser.newPage();
  await second.setViewport(viewports.desktop);
  await second.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await page.bringToFront();
  await fill(page);
  await send(page);
  check("First tab signed in", new URL(page.url()).pathname === "/admin", page.url());
  await second.bringToFront();
  await fill(second);
  await send(second);
  text = await words(second);
  check("The second tab's old form lands on the home page", new URL(second.url()).pathname === "/admin", second.url());
  check("No error page in the second tab", !/server error|went wrong|Not found/i.test(text));
  await screenshot(second, "sign-in-form-second-tab-desktop");

  // 3. Signed in already: the sign-in address goes home.
  await second.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  check("The sign-in address goes home when signed in", new URL(second.url()).pathname === "/admin", second.url());
} finally {
  await browser.close();
}
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} passed`);
process.exit(failed ? 1 : 0);
