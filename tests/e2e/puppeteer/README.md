# Puppeteer browser checks

Real-browser checks for Student Sync using `puppeteer-core` and the system Chrome (no browser download; dev-only
dependency of this package). The Playwright suite in `../tests` is unchanged and still the regression suite.

```bash
cd tests/e2e && npm ci                       # installs puppeteer-core alongside Playwright
npm run puppeteer:smoke                      # opens http://localhost:5090 (API :5080 + web must be running, demo seeded)
BASE_URL=none npm run puppeteer:smoke        # no app needed: proves Chrome launches and screenshots work
```

* `browser.mjs` — launch helper (`PUPPETEER_EXECUTABLE_PATH` overrides the Chrome path, `HEADED=1` shows the window),
  viewports 375/768/1440, `signIn(page, users.student)`, console-error and failed-request collectors, `screenshot()`.
* `smoke.mjs` — the smoke script above.
* `ui-audit.mjs [prefix] [roles] [viewports]` — full-page screenshots of every main page per role at 375/768/1440
  into `screenshots/<prefix>/`, with overflow, < 40 px touch targets, console errors and failed requests per page.
* `edge-check.mjs [width]` — elements past the right gutter at phone width (`html { overflow-x: hidden }` hides
  these from a plain `scrollWidth` check).
* `ui-refresh-detail.mjs` — viewport-sized captures of dashboards, stacked tables and the bottom-sheet dialog.
* `install-banner.mjs` — the PWA install banner on the sign-in page and the shell at 375/768/1440 (synthetic install
  event, Install / Not now / 14-day snooze, iPhone Share steps, standalone, keyboard, touch targets, axe). `INSTALL_USER`
  overrides the account that signs in.
* `class-day.mjs` — the class day: times follow the device (India, then Saudi), the next class card on the student home
  with its countdown, the missing-link notice and Join appearing by itself once the teacher adds their class link; Doubt
  Centre counts and sections for student and teacher; the teacher's class link on Profile. Books a class a few minutes
  ahead and cancels it afterwards.
* `upload-after-reconnect.mjs` — a file chosen while the live connection is down (what a phone's file picker causes) is
  not lost: on Ask a doubt (a student) it drops the connection, attaches a file and lets the page reconnect; the
  attachment appears once. Then the ordinary case attaches it exactly once. The doubt is never sent.
* `video-upload.mjs` — direct upload with a progress bar: a 40 MB video on a slowed line shows the bar moving and
  "n% · x MB of 40.0 MB", survives the live connection dropping half-way, cannot be closed by accident, and is saved
  exactly once; *Cancel upload* saves nothing; the Recordings form uses the same bar; a class's Materials form uploads
  a 35 MB file with the bar (once) and refuses one over 50 MB before sending; the upload addresses refuse a request
  without the app's header, an unknown kind, a student and a signed-out browser; axe; phone and desktop screenshots.
  Removes what it added.
* `student-shell.mjs` — the student's phone shell: five tabs in order (Home, Subjects, Learning, Doubts, Messages) at
  320/375/430/768 with 44 px targets and no overflow, each tab selected with its whole label, Messages opening
  `/messages`; the home's "Go to" grid (six equal, aligned tiles, three across, at four widths, every tile opening its
  page); teacher and admin still have four tabs; axe.
* `push-notifications.mjs` — notifications on this device (Web Push), a real round trip through Chrome's push service
  (needs internet): the "Turn on notifications" strip at 375/768/1440 and "Not now"; with permission allowed the device
  subscribes and Profile shows *This device — On*; *Send a test* and a real announcement arrive as system notifications
  with their link; a device the server has forgotten is set up again by *Send a test*; *Turn off* and sign-out end the
  subscription and nothing more arrives. A first message that Chrome's push service drops is sent again (the run says
  how many sends it took).
* `session-persistence.mjs` — *Keep me signed in*: persistent cookie, still signed in after closing the browser and after
  a web restart (`RESTART_WEB="<command>"`), encrypted store (`SESSION_DIR=<Sessions:StorePath>`), sign-out, unticked case.
* `screenshots/` — git-ignored output; copy reviewed images into `docs/screenshots/` if they should be kept.
* Credentials: `E2E_PASSWORD` or `DEMO_PASSWORD` in the git-ignored repo `.env`; demo users are fictional
  (`*@horizon.example.test`). Never put real student data or secrets in scripts or screenshots.

Write new checks as `puppeteer/<flow>.mjs` importing from `browser.mjs`; run with `node puppeteer/<flow>.mjs`.

Daily role journeys and the student-first planner (read-only, no records created):

```bash
node puppeteer/daily-class-planner.mjs
```

Covers admin, teacher and student home at 375/768/1440px, student selection,
one-to-one-only planner controls, and the required preview before saving.

`play-learn.mjs`: Play & learn. A throw-away student plays every game through the screens (locked until study, question, Sudoku, word search, guess, chess, prize), then the admin and a teacher use `/play/manage`. Run: `node play-learn.mjs`.
