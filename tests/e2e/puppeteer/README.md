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
* `upload-after-reconnect.mjs` — `FilePicker`: a picture chosen while the live connection is down (what a phone's file
  picker causes) is not lost. On Question bank ▸ New question it drops the connection, chooses the picture and lets the
  page reconnect; then the ordinary case. The question is never saved.
* `completed-classes.mjs` — a student's completed classes in one list: the way in (menu, Home ▸ Go to, Timetable), a
  finished class before and after its report is shared and a note published, search by topic and note title, the
  "no match" state, the note link opening the class's notes, phone and tablet, a teacher refused, and a cancelled
  class leaving the list. Books one past class through the API and cancels it.
* `security-policy.mjs` — the Content-Security-Policy: walks the public pages and the main pages of admin, teacher and
  student and fails if the browser refused a script; an injected inline script must not run, the maths renderer must
  load with its integrity hash, the offline page and the print button must still work. Changes nothing.
* `small-notes.mjs` — a failed sign-in keeps the email in the form and never in the address; a student's name on
  Profile is read-only and says to ask the centre, a teacher's is their own.
* `password-change.mjs` — a changed password gives the browser a new session cookie and a copy of the old one is
  signed out. It makes and deletes a student, so it refuses any address but this machine.
* `admission-test.mjs` — the admission test end to end: the admin makes a paper, uploads the Class 12 question list,
  must tick every right answer, and sends it to a newly admitted student; the student gets the popup (Start or
  Later), cannot leave a started test, hands it in and sees the marks at once; the parent and the admin see them too.
  Phone and desktop screenshots. It makes and deletes a student, a parent and a paper, so it refuses any address but
  this machine.
* `family.mjs` — the parent portal: the admin admits a student with a parent's email (two one-time passwords), the
  teacher shares a class report with a chapter and a quick check, the parent signs in, must choose a password, sees the
  family home at 375/768/1440 with no Join link and can open nothing else, rates the teacher and asks for a meeting,
  the admin answers at `/admin/family`; mentor, Chapters, People ▸ Parents, the student's `/my-teachers` and the
  enquiry form's "Best time to call". Removes what it made. Needs the local test database (`PG_URL`).
* `class-report.mjs` — the teacher's report after a class: written on the class page and saved as a draft (the student
  sees nothing), shared (the student's class page shows it on a phone and the notification opens it), listed under
  *What we covered* on the monthly progress report, then no longer shared. Books one past class through the API and
  cancels it; the monthly report row is added to the **local** test database with `psql`, as in `progress-report.mjs`.
* `progress-report.mjs` — a monthly progress report as a page: the teacher sends a prepared report and gets *Open to
  print*; the student finds it under My progress ▸ Monthly reports, opens it on a phone and a desktop, sees the figures
  and the remark, and the print layout shows the report without menus; the notification opens it; another student and
  another teacher cannot open it. It adds (and removes) one draft report in the **local** test database with `psql`
  (`PG_URL`; refuses a database that is not on localhost), because reports are otherwise prepared at month end.
* `attachment-upload.mjs` — attachments sent by the browser as soon as they are chosen: on Ask a doubt two files chosen
  while the connection is down are both attached once, a slow one shows the bar and makes *Send to teacher* wait, one
  over 15 MB is refused before sending, and the doubt is sent with its files; the teacher replies with a file; the
  teacher attaches a file to an assignment; a student attaches a file to their work and it is kept with the draft; the
  upload addresses refuse a request without the app's header, a kind that has its own address, and a student attaching
  to an assignment. Deletes the doubt it sent.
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
