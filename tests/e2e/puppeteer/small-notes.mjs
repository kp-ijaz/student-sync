// The small notes of the 2027-01-02 security check that a browser can see:
// a failed sign-in shows the form again with the email filled in, and the email is never in the address;
// a student's name on Profile is the centre's to change (read-only, and says so), a teacher's is their own.
// Run: BASE_URL=http://localhost:5090 node small-notes.mjs
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot } from "./browser.mjs";

let passed = 0, failed = 0;
const check = (ok, name, detail = "") => { ok ? passed++ : failed++; console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

const browser = await launch();
try {
  for (const [size, viewport] of [["desktop", viewports.desktop], ["mobile", viewports.mobile]]) {
    const context = await browser.createBrowserContext();
    const { page } = await newPage(context, viewport);
    const email = `nobody-${size}@nobody.example.test`;
    await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
    await page.type("#email", email);
    await page.type("input[type=password]", "not-the-password");
    await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click("button[type=submit]")]);
    check(page.url().includes("/login?error="), `${size}: a wrong password comes back to the form`, page.url());
    check(!page.url().includes("email") && !decodeURIComponent(page.url()).includes(email), `${size}: the email is not in the address`);
    check(await page.$eval("#email", e => e.value) === email, `${size}: the email is still filled in`);
    check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), `${size}: no sideways scroll`);
    await screenshot(page, `small-notes-sign-in-${size}`);
    await context.close();
  }

  for (const [who, account, readOnly] of [["student", users.student, true], ["teacher", users.teacher, false]]) {
    const context = await browser.createBrowserContext();
    const { page } = await newPage(context, viewports.mobile);
    await signIn(page, account);
    await page.goto(`${BASE_URL}/profile`, { waitUntil: "networkidle0" });
    await page.waitForSelector("#pn");
    check(await page.$eval("#pn", e => e.readOnly) === readOnly, `${who}: the name field is ${readOnly ? "read-only" : "their own"}`);
    check((await page.$("#pn-help") !== null) === readOnly, `${who}: ${readOnly ? "it says to ask the centre" : "no note about the centre"}`);
    await screenshot(page, `small-notes-profile-${who}`);
    await context.close();
  }
} finally {
  await browser.close();
}
console.log(`\n${passed} of ${passed + failed} checks passed`);
process.exit(failed ? 1 : 0);
