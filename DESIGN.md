# Student Sync — Design System

**LEARN • CONNECT • GROW.** Student Sync is a calm, trustworthy workspace for tuition centres, teachers, students and parents. The interface should feel organised and friendly, never noisy. Every screen answers "what do I need to do next?" first.

This document is the single source of truth for web (Blazor, `src/StudentSync.Web/wwwroot/css/app.css` `:root` tokens). The Flutter token file (`mobile/student_sync/lib/core/theme/tokens.dart`) mirrors it, but the Flutter app is **parked for this phase** (owner decision 2026-11-04): change web tokens only, and re-sync Flutter when the app is re-enabled.

**One look on every platform (2026-11).** The owner approved the Flutter app's visual language; the web app now uses the same radii, shadows, filled inputs, gradient, photos, illustrations and loading mark. The one deliberate difference is navigation: the web keeps its grouped side menu (§4) and never shows a bottom bar or top navigation.

## 1. Brand tokens

**The brand is data, not code (owner request 2026-12-22).** Name, tagline, logos, six colours and two fonts are kept
per institute and edited in **Admin ▸ Branding**; nothing below needs a code change to alter. The values shown are the
built-in **BellMates** brand ("Together till the last bell."), which applies until the admin saves another.
`App.razor` writes the saved brand as `<style id="brand-theme">` after `app.css`; `BrandTheme` (Web `Services/Branding.cs`)
derives every brand token from the six colours and darkens or lightens where needed so text keeps AA contrast.
Components must use these tokens and never a literal brand colour, the brand name or a logo path
(use `BrandLockup`, `BrandMark`, `BrandName`, `AppTitle`).

| Admin colour | Built-in | Tokens derived from it | Use |
|---|---|---|---|
| Dark background | `#071F3C` Midnight | `--ss-dark` | Side menu, sign-in panel, phone status bar |
| Text on dark | `#F1FFFA` Frost | `--ss-on-dark` | Words on the dark background |
| Headings and text | `#021E5A` Ink | `--ss-ink`, `--ss-ink-rgb`, `--ss-hairline` | Headings, primary text, hairlines and shadows |
| Main colour | `#009EA0` Teal | `--ss-main` (darkened to AA with white), `--ss-main-700`, `--ss-main-deep`, `--ss-main-50`, `--ss-main-100`, `--grad-brand` | Buttons, links, focus rings, selected states |
| Bright accent | `#21D8C2` Aqua | `--ss-bright`, `--ss-on-bright`, `--ss-accent-deep`, `--ss-accent-text` | Small highlights (selected-menu marker, "live"/"next"). Never body text |
| Soft accent | `#ACF7D6` Mint | `--ss-soft`, `--ss-soft-50`, `--ss-on-soft` | Gentle panels (next class) |

Also derived: `--ss-bg`, `--ss-fill`, `--ss-border` (neutral surfaces tinted towards the main colour).

Fixed, not part of the brand (meaning must not change with the theme): `--ss-white`, `--ss-slate #64748B`,
`--ss-success #16A36A`, `--ss-warning #F59E0B`, `--ss-error #E5484D`, `--ss-info #0EA5E9`, `--ss-text #1E293B`,
`--ss-text-2 #475569`, and the money/warning set `--ss-warn-50 #FFF4E5`, `--ss-warn-deep #C2410C`, `--ss-warn-text #9A5B00`
(money due, loss, warnings).

Rules enforced on save (server and page): dark background and heading colour at least 7:1 against white; text on dark
at least 4.5:1 against the dark background. Slate Grey is for icons, borders and large text only (4.3:1 on the page
background).

**Logo.** BellMates: the "bm" symbol (two mates under one arch, bell and cap) with the name in Poppins Bold — a wide
logo and a symbol, each for light and dark backgrounds, plus an app icon. Files and usage: `docs/brand/README.md`.
The built-in artwork is used only while the name is "BellMates"; under another name an empty slot shows the name as
text (and its first letter as the mark), so a new brand never appears beside the old logo. The sign-in panel carries
the logo, the service line, the tagline as headline and the "double arch" line drawing.

**Dark mode** is not shipped in v1 (documented limitation); tokens are defined as CSS custom properties so a dark palette can be added without touching components.

## 2. Typography

- Headings: **Poppins** (600/700). Body, tables, numbers: **DM Sans** (400/500/600) — built-in BellMates fonts; both are chosen in Admin ▸ Branding from a fixed list (Poppins, DM Sans, Inter, Plus Jakarta Sans, Nunito, Montserrat, Lexend, Manrope) and reach CSS as `--font-head` / `--font-body`. `font-variant-numeric: tabular-nums` for statistics.
- Scale (px / line-height): Display 28/36 · H1 24/32 · H2 20/28 · H3 16/24 · Body 14/22 · Small 13/20 · Caption 12/16.
- Headings are never larger than 28 px inside the app shell. Sentence case everywhere ("Schedule one-to-one", not "Schedule One-To-One").
- Arabic uses the system Arabic stack (`"Noto Sans Arabic", Tahoma`) and the page switches to `dir="rtl"`.

## 3. Spacing, radius, elevation

- Spacing scale: **4, 8, 12, 16, 24, 32, 48, 64** px (`--sp-1` … `--sp-8`). No other values.
- Radius (web and mobile): cards **20 px** (`--r-card`), controls — buttons, inputs, selects — **14 px** (`--r-control`/`--r-btn`), sheets and dialogs **28 px** (`--r-sheet`), pills, segmented tracks, badges and avatars **999 px**. Hero cards use 24 px.
- Elevation: cards are white with a 1 px hairline (`--ss-hairline`) and a soft diffuse navy shadow `--shadow-1: 0 1px 2px rgba(11,40,84,.04), 0 8px 24px rgba(11,40,84,.06)` (= `SsShadow.card`). `--shadow-2` for menus, dialogs and hovered link cards. No coloured or glowing shadows.
- Controls: inputs/selects/textareas are **filled** (`--ss-fill`) with no resting border and a **1.6 px blue border** (+ faint ring) on focus; buttons are **48 px** tall (`.btn-sm` and `.select-sm` 36 px in dense desktop tables; on phones < 768 px they grow to 44 px, as do toggle-group buttons, `.check` rows and chip remove buttons, so every touch target is ≥ 44 px). `.btn-pill` makes a fully rounded button (sign-in, state actions).
- Gradient (`--grad-brand`) only on: the sign-in hero, `HeroCard` (profile header, progress summary, a role's home hero), the selected pill of `Segmented`/`PillTabs`/`.segmented`/`.tabs`, and the initials avatar. Nowhere else.

## 4. Layout & breakpoints

| Name | Width | Shell |
|---|---|---|
| Mobile | < 768 px | Mobile-app shell: app bar (menu button, page title, bell, photo avatar) + floating four-tab bar + side menu as a drawer; single column; tables become stacked cards; calendar becomes a compact month grid with dots |
| Tablet portrait | 768–1023 px | Same mobile-app shell (app bar + floating tab bar + drawer); 2-column grids |
| Tablet landscape / desktop | ≥ 1024 px | Fixed 248 px navy side menu (always visible); content max-width 1280 px |

Navigation is a single side menu with collapsible groups (for example *Classes ▸ Timetable / Add classes / Pre-recorded videos*), defined per role in `Navigation.For` (`Services/UiServices.cs`). The group containing the current page opens automatically, and exactly one link is marked current (the longest matching path). There is no top navigation.

**Phones and tablets (< 1024 px) use the Flutter app's shell (owner request 2026-11-04: the PWA must match the mobile app).** `Navigation.Tabs(role)` defines the same four tabs as `role_shell.dart` — student *Home · Subjects · Learning · Doubts · Messages* (the fifth tab is the web's own, owner request 2026-12-29, students only: unread count as a red badge, `.tabbar.five` narrows the selected pill, and below 360 px the selected tab is icon-only too), teacher *Home · Classes · Students · Tasks*, admin *Home · Students · Classes · Reports* — rendered by `MainLayout` as a floating bar (16 px side margins, 12 px above the home indicator via `env(safe-area-inset-bottom)`, 72 px high, 28 px radius, frosted white, floating shadow). The selected tab is a navy pill with icon + label and grows to twice the width; the others are icon-only fill tiles with tooltips. A tab also owns its child routes (for highlighting only, e.g. `/timetable` and class pages under *Subjects*; `/assignments`, `/exams`, `/videos`, `/learning-plan` under *Learning*). Everything not in the four tabs stays reachable from the drawer (menu button). Content keeps 100 px + safe area of bottom padding so the last card and the toasts clear the bar; a page's single primary action may float above the bar with `.fab-mobile` (used by Doubt Centre's *Ask a doubt*, like the mobile FAB). On desktop (≥ 1024 px) nothing changes: docked side menu, no tab bar.

- **Student:** Dashboard · Subjects (`/subjects`) · Timetable (`/timetable`) · Completed classes (`/completed-classes`: finished classes by month as timetable cards, each with *Covered*, *Homework* and a pill link per thing it holds) · Learning (`/learning`, one page with pill tabs Assignments · Exams · Videos; `/assignments`, `/exams`, `/videos` keep working) · Doubt Centre · AI assistant · *Communication ▸* Messages, Announcements. No Library (notes belong to each class page; `/library` still works for existing links) and no Progress item (it opens from Profile → *My progress*).
- **Teacher:** Dashboard · *Classes ▸* Timetable (`/sessions` calendar), Add classes, Pre-recorded videos, Availability · *Teaching ▸* Students, Tasks (`/teacher/tasks`), Assignments, Exams, Question bank, Doubt Centre · *Communication ▸*.
- **Admin:** unchanged.

The top bar sits on the page background (translucent, no white strip). On desktop it holds, at the end, white circle buttons for Messages, Notifications (with a red count) and Sign out, then the user's photo avatar (initials fallback) linking to Profile. Below 1024 px it becomes the mobile app bar: menu button, the **page title** (published by `PageHeader` through `ShellState`, 22/28 Jakarta navy; the page's own `h1` is then visually hidden but kept for assistive tech and focus; dashboards without a `PageHeader` show the tab name), then only the bell and the avatar — Messages moves to the drawer (with its unread count) and Sign out to Profile, as in the app. The dashboards use the app's `HomeGreeting` header (photo, "Good evening", first name).

Page anatomy: `PageHeader` (title, optional subtitle, primary action on the right) → optional `FilterBar` → content cards. One primary action per page.

**Phones (< 768 px), 2026-11 refresh:** `PageHeader` actions fill the width; `.form-actions` stack full-width in markup order (primary last, nearest the thumb) — visual order always equals focus order; `Modal` becomes a bottom sheet (28 px top corners, grab handle, actions sticky at the bottom, above the home indicator); toasts span the width above the tab bar. `table.stack-mobile` rows become cards: the first cell is the card title (no label), the other cells are *label | value* rows that wrap long text, and the unlabelled action cell is a row of full-size buttons at the bottom. Tables that are not stacked always sit in a `.table-wrap` so only the table scrolls, never the page. On tablets (768–1199 px) the admin dashboard's side cards sit two-up (`.dash-aside`).

**Public website (`/tuition/…`).** The public pages and the admin preview share `Components/Website/SiteView.razor`
and the brand colours, fonts and logos from Admin ▸ Branding. The home page pairs a large headline and demo action
with `LessonVisual.razor`. An uploaded hero photo takes precedence over the student cutout. The syllabus list comes
from published classes. The mini maths lesson runs locally in a native dialog and stores no answers. With
JavaScript disabled, the hero shows a live class badge. The benefits strip leads into institute figures, a class picker with native radio buttons,
photographic subject cards, a teacher directory, the learning approach and a timeline of enrolment steps.

The blog (`Components/Website/SiteBlog.razor`) reuses the course card (`.site-course-card`) for post cards and the
information hero for the list; a post is a single 860 px column (`.site-post-*` in `bellmates-site.css`) ending with the
enquiry panel and class chips. The admin editor is `SiteBlogEditor.razor` (`.blog-*` in `app.css`).

The landing and Contact pages share `CallbackSection.razor` when Website enquiry form is enabled under
Marketing ▸ Team. The form and free demo dialog submit to the public enquiry endpoint, with a plain POST
fallback. The team receives website leads in Marketing ▸ Leads. Class and subject selectors use the published catalogue where available.
Without a catalogue, Classes 1–12 and common subjects let parents express a preference. These selections
appear in “Asked about” alongside the topic and message. Configured classes retain their grade IDs. Keep the editor preview disabled and use fictional details in UI tests.

The student portal tour in `PlatformTour.razor` uses desktop and mobile screenshots of the seeded demo
account from the web app. Only use demo records for public captures. The tour is enabled by default and
can be switched off independently under Website ▸ Sections. The radio controls work without JavaScript.
The phone layout shows both devices by default. The device switch keeps the selected screen when
visitors change between the combined view, phone and web. On the public page, each screen opens
in a dialog. Zooming a web screenshot lets visitors pan it without triggering a slide change.

`wwwroot/css/bellmates-site.css` styles the public site over the base layouts in `public-site.css`. Use
`@container site` for layout changes so the editor can show the phone layout. On phones the primary action stays beside the menu in the header. Home and Contact show Request a call.
Other public pages show Free demo when enquiries are open. Demo dialogs open only on request.
Keep the bottom of the screen clear for reading and using the study planner. The enquiry links work without JavaScript. The dark hero uses the on-dark logo and a mint halo.
`wwwroot/js/lesson-scene.js` draws the books, pencil and molecule with WebGL. The opening motion settles after 4.5 seconds and the scene responds to scrolling and pointer movement. It pauses offscreen, in a hidden tab or while a dialog is open. The editor, reduced-motion layouts and devices
without WebGL use `images/welcome/lesson-models.webp`. The paper plane, timeline and section entrances in
`public-site.js` follow scrolling and respect reduced motion.

## 5. Components (web: `Components/Shared`, Flutter: `lib/core/widgets`)

A live gallery of the web components with sample data is at **`/dev/ui`** (development environment only).

| Web component / class | Flutter | Purpose and key parameters |
|---|---|---|
| AppShell / Sidebar / TopBar (`MainLayout`) | `RoleShell` | Role-aware side menu from `Navigation.For`; active item = lighter background + 3 px orange bar |
| `PageHeader` | app bar title | Title, subtitle, optional breadcrumb and one primary action |
| `.card` (+ `.tight`, `a.card`) | `SsCard` | White, 20 px radius, hairline + soft shadow, 24 px padding (16 px on phones) |
| `HeroCard` (`.hero-card`) | `HeroCard` | Gradient card; content white. `AriaLabel` |
| `IconTile` | `IconTile` | Icon on a tinted rounded square. `Icon`, `Tone` (blue, navy, green, orange, amber, red, slate, violet, info), `Size` (sm 32 / md 38 / 40 / lg 48) |
| `Badge` (`.badge.dot`) | `StatusBadge` | Status pill: tint + dot + text from `StatusStyles.For(...)`. `Style`, `Dot` |
| `TagPill` | `TagPill` | Neutral filled label (teaching mode, codes). `Label`, `Icon` |
| `GlassPill` | `GlassPill` | Translucent pill for text on photos/heroes. `Label`, `Icon`, `Live` (orange dot) |
| `SectionHeader` | `SectionHeader` | Icon tile + h2 title + count pill + optional "See all ›". `Title`, `Icon`, `Tone`, `Count`, `LinkHref`/`LinkLabel`, `Trailing`, `Level`, `Id` |
| `Segmented<TValue>` (`.seg`) | `SsSegmented` | Single choice: rounded track, gradient pill slides under the choice; native radios (arrow keys). `Options` (`Option(Value, Label, Icon?)`), `@bind-Value`, `Label` |
| `PillTabs<TKey>` | `SsTabBar` | ARIA tablist + tabpanel, sliding gradient pill, ←/→/Home/End (`js/app.js`). `Tabs` (`Tab(Key, Label, Count?, Icon?)`), `@bind-Active`, `Label`, panel as child content. Only for parallel lists, ≤ 4 tabs |
| `.segmented`, `.tabs` | — | Existing aria-pressed toggle groups and role=tablist bars, restyled to the same rounded track + gradient selection |
| `ListGroup` + `ListRow` | `SsListGroup`/`SsListRow` | Inset grouped settings rows. Row: `Icon`, `Tone`, `Title`, `Subtitle`, `Href` (link) or `OnClick` (button), `Trailing`, `ShowChevron` |
| `ShortcutGrid` | `ShortcutGrid` | Exactly four compact pill links in a 2×2 grid. `Items` = 4 × `ShortcutItem(Label, Href, Icon, Tone)` |
| `InlineEmpty` | `InlineEmpty` | One quiet "nothing here" line inside a section. `Text`, `Icon` |
| `ClassCover` | `ClassCoverImage` | Subject cover photo + navy fade + overlay slot. `Subject`, `Title`, `Height`, `Href`, `ShowTitle`, `Shade`. Photo from `ClassCovers.For(subject, title)` (same keyword order as `class_cover.dart`) |
| `Avatar` | `UserAvatar` | Photo or initials (first + last, bracketed suffixes ignored) on the gradient. `Name`, `PhotoUrl`, `Size` (sm/""/md/lg/xl), `Ring`, `Decorative` |
| `TeacherPhotoCard` | `TeacherPhotoCard` | Portrait card: photo (or initials), name + subject over a fade, arrow tile when `Href` is set |
| `StatCard`, `MetricTile` | `StatCard`, `MetricTile` | Figures from the API only. `StatCard`: `Label`, `Value`, `Hint`, optional `Icon` + `Tone` (an `IconTile` beside the label; dashboard stats map their `StatDto.Key` through `StatIcons.For`, never the label). Lay out stat rows with `.stat-grid` (rows always fill: 2-up on phones, no holes). `MetricTile` expands (details/summary) to "How is this calculated?" |
| `BrandSpinner`, `LoadingView` / `Skeleton` | `BrandSpinner`, `LoadingView` | `LoadingView` renders a `Skeleton` (shimmering placeholders shaped like the content: `list`, `page`, `block`), used by `DataView`, route authorisation and redirects. `BrandSpinner` (the logo's turning star) remains for the native app |
| `StateView` | `EmptyState`/`ErrorState`/`ForbiddenState` | Illustration (`Illustrations.*`: empty, search, offline, server_error, access_denied, not_found, all_done, questions, mailbox) + title + message + actions; `Compact` shows the icon on two soft discs |
| `DataView` | `AsyncView` | Every data region: loading → error (offline/server/403/404 illustration, Retry) → empty (`EmptyIllustration`, or derived from `EmptyIcon`) → content. `Compact` for tight cards |
| `SessionItem` / SessionCard | `SessionCard` | Time in viewer's zone (+ organiser zone when different), type badge, Join |
| `Modal`, `Toasts` | dialogs, snack bar | Focus-trapped dialogs (28 px radius; bottom sheet on phones); toasts announced politely |
| `InstallBanner` | — (native app) | Offer to install the PWA: a white strip at the very top of the sign-in page and of the shell (above the app bar, scrolls away) with the mark, "Install Student Sync", an **Install** button (36 px; 44 px below 1024 px) and a 44 px *Not now* icon button. Rendered hidden; `js/app.js` shows it when the browser reports the app is installable (`beforeinstallprompt`), or with the Share-menu steps on iOS, which has no install API. Never shown inside the installed app; hidden for 14 days after *Not now*. Present in both layouts, so it also appears on `/dev/ui` |
| `PersonRow` (`ul.plist`) | — | Compact person list for phones and tablets (< 1024 px; desktop keeps the table, wrapped in `.desk-list`): avatar, name (two lines max), one facts line (`Meta`), optional `Detail` line, optional `Status` badge (only for a non-normal state, e.g. Inactive), up to two 44 px `icon-btn` `Actions` each named for the person. The row opens the person (`Href`) or a dialog (`OnOpen`). Used by Students and Teachers |
| `HoursPanel`, `PersonCalendar` | — | Attendance & hours for one person (This month / All time) and a month calendar of their classes; used on student and teacher profiles |
| `.badge.removable` + `.chip-remove` | — | A chip whose text wraps, with an icon remove button (`aria-label` names what is removed); 44 px target on phones |
| `PhotoEditor` | profile photo sheet | Upload/change/remove a photo; optional `Info` content beside the photo |
| `TimeZoneSelect` | time-zone picker | IANA ids with the current offset |
| `Student/AssignmentCard` | `AssignmentCard` | One assignment for a student: clipboard tile (green; red when overdue and not handed in), title + submission badge, "Due … · marks" (red when overdue), teacher · class. Used by Learning, `/assignments`, the student home and the class page |
| `Shared/NextClassCard` | — | The first card of the student home, always present: "Next class"/"Live now" flag, countdown, title, day · time · teacher, then exactly one of: `JoinButton` (15 minutes before until the end), "Join opens here at …", a warn note when the teacher has no class link, or the empty line. Left border in `--ss-main`; refreshes itself every 20 s. Stays first on phones (`order:-2`) |
| `.doubt-counts` | — | Doubt Centre's three counts by whose turn it is (mine · theirs · solved); the reader's own count is tinted `--ss-warn-50` when above zero; each links to its section. Badges on `DoubtCard` come from `StatusStyles.ForTurn` |
| `Shared/LiveRefresh` | — | Renders nothing. Put it on a page people leave open: it calls the page's quiet `OnRefresh` when a notification arrives for the person and every 60 s. The refresh must keep what is on screen if the fetch fails and must not show a loading state |
| `Student/ExamCard` | `ExamCard` (learning_screen.dart) | One exam for a student: navy tile, title + status ("In progress" while an attempt is open), subject · questions · marks · minutes, window and attempts, best score or release note, then *Start exam* / *Resume exam* / *View result* |
| `MainLayout` tab bar (`.tabbar`) | `FloatingNavBar` (role_shell.dart) | Phone/tablet floating tab bar (four tabs; five for students); see §4 |
| AIReviewPanel / ApprovalBar | — | AI content always labelled "AI draft — not visible to students until approved" |

Pages: `NotFound` (404 illustration + "Go to home"), `Forbidden` and the router's not-authorised state (access_denied illustration). Photos live in `wwwroot/images/covers`, `wwwroot/images/welcome` (Pexels, see `images/CREDITS.md`); illustrations in `wwwroot/illustrations` (unDraw, see its `CREDITS.md`).

Status colour mapping (single source: `StatusStyles.cs` / `status_styles.dart`):
Scheduled → blue · Live → orange · Completed → green · Cancelled → slate (strikethrough title) · Present → green · Late → amber · Absent → red · Excused → slate · Doubt New/Assigned → blue · InProgress → info · Answered/PendingConfirmation → amber · Resolved → green · Reopened → red · AI AwaitingTeacherReview → amber · Approved → blue · Published → green · Rejected/Failed → red.

Teaching mode labels: **Batch class**, **Group session**, **One-to-one**, **Private group**.

## 6. Accessibility

- WCAG 2.2 AA: contrast ≥ 4.5:1 for text, 3:1 for UI boundaries and focus indicators.
- Visible focus: 2 px blue outline + 2 px offset on every interactive element; never remove outlines.
- All inputs have `<label>`s; errors are linked with `aria-describedby`; status changes announced via a polite live region (toasts).
- Touch targets ≥ 44×44 px on mobile.
- Times always include the time zone abbreviation/IANA id when it differs from the viewer's.
- Don't rely on colour alone: badges carry text; attendance uses text + colour.

## 7. Motion

150–200 ms ease-out for hover/press and drawer transitions; no parallax or decorative animation. Respect `prefers-reduced-motion` (disable transitions).

## 8. Voice

Plain, warm, specific. Say what happened and what to do next ("Attendance saved for 5 students", "This exam opens on Mon 3 Nov at 19:00 (Asia/Dubai)"). Never claim an external action succeeded unless the API confirmed it (e.g. "Email delivery is not configured" rather than "Email sent").

## 9. Native mobile app (Flutter) — 2026-11 refresh — PARKED

> **Out of scope this phase (owner decision 2026-11-04).** Kept as the record of the approved mobile design for when the app is re-enabled. Do not apply or verify these rules now; this phase ships the web portals and PWA only.

The Flutter app shares the brand colours, typefaces and voice above. Since 2026-11 the web uses the same surface language (§3, §5); what remains mobile-only is the bottom navigation, the splash/welcome flow and touch-specific patterns. The web keeps its side menu (§4).

- **Navigation:** a floating white bottom bar with **at most four tabs** (asserted in `RoleShell`); the selected tab is a navy pill showing icon + label, the others are icon-only rounded squares (tooltips and screen-reader labels on all). Student: Home · Subjects · Learning · Doubts. Teacher: Home · Classes · Students · Tasks. Profile is not a tab: it opens from the initials avatar at the top right of every tab, next to the notification bell. Tapping the current tab returns it to its first screen.
- **Icons:** Lucide (`lucide_icons_flutter`, MIT) everywhere, 2 px stroke. Icons that lead a row sit on a tinted rounded square (`IconTile`) in the row's semantic colour.
- **Radius:** cards 20 px, controls 14 px, sheets/dialogs/bottom bar 28 px, pills 999 px.
- **Elevation:** cards are white with a hairline (`#0B2854` at 8%) and a soft diffuse navy shadow; no coloured or glowing shadows.
- **Photography:** real photos only, never illustrated people. People: the profile photo uploaded by the user or an admin (teachers/admins seeded with Pexels stock photos in development; students show initials unless they upload one). Classes: one bundled cover photo per subject area (`ClassCovers`, assets/images/covers), with a navy fade at the bottom for overlaid text. Welcome screens: three bundled photos. Credits live next to the files.
- **Cards with photos:** next-class card (cover photo + teacher photo + Join), "Coming up" carousel cards, "Your teachers" portrait grid, class-details cover header with white fact pills. Text on photos uses glass pills (navy 20 % + white border) — never light badges.
- **Illustrations:** unDraw, recoloured to Royal Blue, for empty, search-with-no-results, offline, server error, access denied and 404 states only.
- **Loading:** the logo's book with its star turning (`BrandSpinner`), also on the splash screen.
- **First run:** splash (soft white `#F6F7FE` like the native launch screen, turning star, wordmark below) → three welcome slides (shown once per device; only Skip and Next/Get started) → sign-in (accounts are issued by the institute office; there is no sign-up).
- **Gradient:** the navy → blue gradient (`SsGradients.brand`) is used for the sign-in hero, the profile header, the selected segmented-control pill and the initials avatar. Nowhere else.
- **App bars** sit on the page background (no white bar) with a 22 px Plus Jakarta Sans title. Home tabs show the mark, a time-of-day greeting and the first name.
- **Subjects (students):** the institute follows CBSE/NCERT (Classes 1–12; Science/Commerce/Humanities in 11–12). *Subjects* groups the student's subjects as **Core** (same for everyone in the standard), **Languages** (their second/third language, labelled with the slot) and **Additional** (subjects the admin added for that student only), as a 2-column photo grid with teacher, progress and next class. A subject opens on a cover header, counts and the next class, then three pill tabs: **Videos** (watchable first, then "Unlocks later"), **Classes** (an Upcoming | Past switch; a class opens its notes, assignments and recording) and **Syllabus** (chapters with status markers; the chapter being taught opens by itself). Notes are never pooled per subject: they belong to the class they came from.
- **Timetable:** a week strip (dots on days with classes) and the chosen day hour by hour — start/end time on the left, a subject-coloured card (cover thumbnail, teacher, status or Join when live) on the right; a Day/Month switch keeps the month calendar. Home shows *Today's timetable* the same way.
- **Class page:** notes and assignments come first (they are added after the live class), then videos, recordings, materials and attendance. Join appears only from 15 minutes before a class until it ends.
- **Teachers add to a class** from its page ("Add to this class"): once the class has **ended**, a note with the key points (typed, or an AI draft from the recording approved in the web app) and an assignment for the class's students; at any time, optionally, a video from the phone with its unlock time (before/after the class, with an offset).
- **Progress** (attendance, assignments, exams…) has its own screen, *My progress*, opened from a menu row on Profile and from the Home shortcut: an attendance ring with lessons attended and active weeks, then every measure with how it is calculated.
- **Home shortcuts:** four compact pill buttons in a 2×2 grid (students: Timetable, Videos, Homework, My progress; teachers: Timetable, Videos, Grading, Doubts) — chip-sized, never a horizontal scroller.
- **Tabs only where the content is parallel lists:** Learning (Assignments · Exams · Videos) uses the fully rounded pill tab bar (`SsTabBar`). Everything else is one page of stacked sections (icon + title + count): class details (cover header → facts → videos, notes, materials, recordings, attendance; teachers see preparation and attendance first). Doubts: *Open* then *Answered & closed*. Teacher Tasks: to grade, attendance to mark, doubts to answer. Empty sections are left out (or show one quiet line); deep links such as `?tab=attendance` scroll to the section.
- **Controls:** inputs are filled (`#EFF3FA`) without a resting border and gain a 1.6 px blue border on focus; buttons are 48 px tall. The only switch left (Classes: Calendar / Upcoming / Past) is `SsSegmented`: a fully rounded track with a gradient pill that slides under the choice — never a square-edged segment.
- **States:** loading shows the turning star (still under reduced motion); empty, error, forbidden and 404 states show an illustration (or the icon on two soft discs where space is tight).
- Extra mobile tokens: `blueDeep #0A4BB0` (gradient middle), `fill #EFF3FA`, `orangeDeep #C2410C` / `orangeText #9A5B00` (AA-contrast orange for icons/text on light surfaces).

### Student-first daily journeys (2026-11-12)

The three role dashboards use `DailyPath` for three direct, role-specific tasks, with
real navigation targets and tinted `IconTile` components. Cards stack below 768px;
hover and entrance motion stay within 200ms and respect reduced-motion preferences.
`DailyPath` is web/PWA only while Flutter is parked, and is demonstrated in `/dev/ui`.

### Add classes — tuition-centre booking (2026-11-12, replaces the three-step planner)

`/sessions/new` ("Add classes" in the menu, dashboards, student list and profile) is one page
with three numbered cards that follow how the centre writes a student's week
("Hafiz · 4:30 pm · Mon Maths, Tue Science, …"), plus a summary of the student's week:

1. **Student.** Search list, or preselected via `?studentId=`; the picked card shows the student's code and tuition subjects.
2. **Dates and time.** Labelled rows (`.bk-row`: a 96 px label column, hairline between rows, stacked below 768 px):
   Starts (Today / Tomorrow / Next week / Pick a date), For (Just once / 1 week / 2 weeks / 1 month / 3 months /
   Until a date), a From → To strip (`.bk-range`) with the real dates and "N weeks · N classes" (a side becomes a
   date box when it is the admin's to choose), Days, Start time and Length. The time is in the user's zone
   (e.g. UAE time); when the student lives elsewhere a two-way switch offers "<Name>'s time" and the summary says
   what each side sees. Students always see their own time.
3. **Subjects and teachers.** "Same every day" / "Different each day" switch, then the **week list** (`.wk-list`):
   one row per chosen day with its time, subject · teacher (or the per-day `SubjectTeacherPicker`) and a status chip
   (`.wk-state`: "✓ 4 classes", "Clash", "<Name> busy", "Outside hours"). `SubjectTeacherPicker` lists only the
   student's own subjects with **Other subject…**, and only that subject's teachers with **Other teacher…**.
   "Online class?" is an optional disclosure; default is at the centre.

**Booking controls** (Add classes, admission): `.pick` chips — filled pills, 40 px (44 on phones), navy fill when
chosen; `.pick-group.multi` adds a ✓ for multi-select (admission subjects); `.cols-2/.cols-3` give even grids on
phones. `.day-pick` = round 44 px day buttons. `.pair` = two-way switch (white thumb on the fill track; not the
gradient `Segmented` component, whose `.seg` class it must not reuse).

**Clashes** sit inside their day's row (`.wk-row.bad` red edge for a teacher clash, `.warn` amber when only the
student is busy): one sentence ("Daniel is busy then. Daniel and Aisha have Class 10 — Science, 4:30–5:30 PM (2 dates).")
and `.fix` chips from `POST /sessions/batch/check` → `parts[]`: "Use <teacher>" (free teachers of that subject within
their hours; switches that day to per-day subjects), up to two "Move to <time>" (nearby free times 06:00–22:00 for
teacher and student; a per-weekday time), "Skip these N dates" (`SkipDates`).

**Summary** (`.bk-summary`, sticky on desktop): "<Name>'s classes", a 7-day strip (`.wk-strip`: booked days navy with
the subject's initials, clashing days red), the status, plan lines, notes and Create. Below 1024 px the summary follows
the form and `.bk-bar` floats above the tab bar with the status and the Create button.

Not asked: title ("Subject · Student first name"), frequency/interval, chapter, objectives.
Days with the same subject and teacher become one series; the whole plan is checked with
`POST /sessions/batch/check` ~300ms after each change and saved with `POST /sessions/batch`
in one transaction (all classes or none). Saving needs a current check, at least one date, no
teacher clash and "Book anyway" for a student-only clash. Teachers get a "New classes for you"
notification when an admin books them, so the schedule no longer has to be posted in a group chat.

### Admin home — the front desk (2026-11-12)

`/admin` greets like the other dashboards (photo, "Good evening", first name, date · centre) with **Admit student**
and **Add classes**, then: shortcut pills (`.quick-links`: Students, Teachers, Calendar, Doubts, Reports; a sideways
scroller on phones; Fees replaced Doubts on 2026-11-13); one metric strip (`.metric-strip`: Students, Teachers, Classes in
the next 7 days, open Doubts, Fees due "from N students" — each a link, hairline dividers, not five separate cards; Fees
is last so it spans both columns on phones); **Coming up**
(`.home-agenda`: classes grouped Today / Tomorrow / date, large aligned times, a subject-colour bar from the class-cover
keyword groups using the `.tone-*` palette, teacher avatar, an orange "Live now"/"Next" marker); **Needs you**
(`.home-needs`: each alert led by its count with a Review link, or "All caught up"); **Fees due** (`.home-fees`, replaced
the attendance card 2026-11-13: "To collect" total with its counts, the five most urgent students, "collected this
month") and recent activity. Attendance stays on Reports.
Below 1200 px **Needs you** comes first. "Active courses" is not shown (a tuition centre does not work in courses).

### Fees & hours (2026-11-13)

Prepaid hour packages, admin only. **Fees** (`/admin/fees`, side menu, wallet icon): a four-number strip (To collect,
Overdue, Low on hours, Collected this month — not links, so no hover) and `FeesDueList` filtered with `PillTabs`
(All / Owing / Overdue / Low on hours). `FeesDueList` (shared, also on the dashboard card): avatar, short name, "Overdue
by N days" / "Due 3 Nov" / "Paid up · renew hours", the amount (orange-deep when overdue) and an amber/red hours badge
("1.5 h left", "Out of hours", "2 h over"); each row opens `/students/{id}#fees`. **Fees & hours** panel on the student
profile (`StudentFeesPanel`, above progress): three tinted tiles (Hours left with a used/bought meter — green, amber at
≤ 2 h, red at 0 or below; Fees due; Paid), a red note when hours are used up ("Sell more hours or put the student on
hold"), one bordered row per package with its payments, **Take payment** (defaults to the amount due) and **Cancel
package** (only with no payments), and a collapsed list of the classes that used hours. Dialogs: **Sell hours** (10/20/30/50
pills or a number, price, hours count from, pay by, paid now + `MethodPicker` pills), **Take payment**, **Remove payment**
(reason required; the payment stays, struck through). Money reads "AED 4,000" (`Money.Format`, tenant currency).

### Deleted people (2026-11-24)

- The word on screen is **Deleted** (never "archived"). Students and Teachers have a "Show" filter: Current, each
  status, and Deleted (admins only). The Deleted view starts with a grey note (`.deleted-note`) saying what it is, its
  rows offer "Open record" and "Restore", and `FormerBalances` below lists money still open.
- A deleted person's record opens with `.deleted-banner` (what it means + Restore) and offers no "Add classes".
- Fees and Finance never list deleted people; when money is still open they show one orange line (`.former-note`)
  linking to the Deleted view. Nothing is shown when everything is settled.
- Payments: every recorded payment has Edit (pencil) and Delete (bin) through the shared `PaymentEditor`; delete asks
  for a reason.

### Admin home with charts (2026-11-24, owner requests: "see everything here, quickly, kept simple", then "more responsive and professional")

Supersedes the row list of "Admin home — the front desk" where they differ. Greeting + two actions + shortcuts, then
`.dash`:

- **Number tiles** (`.dash-kpis` of `.kpi` links): Students, Teachers, Classes next 7 days, Income this month, Profit
  or Loss this month, Fees due. Each has a tinted icon, the figure on one line, and a note. Income and Profit show the
  change against last month ("▲ 12% vs last month") only when last month had a figure; Fees due shows the overdue count.
- **One card grid** (`.dash-grid`): Money in and out (this month's received / paid out / profit, then two bars per
  month), Attendance ring, Enquiries ring (compact), Students by class, Needs you, Coming up, Fees due.
- **Responsive by the width the page really has** (container queries on `.dash`, so it is right with the side menu
  docked or as a drawer): < 620 px one column with 2 tiles across and Needs you first; 620–1039 px 3 tiles across and
  cards two-up (money, needs and agenda full width); ≥ 1040 px 6 tiles in a row and a 12-column grid (money 8 +
  attendance 4; enquiries, classes, needs 4 each; agenda 8 + fees 4).
- The recent-activity card was removed (it lives in the audit log). Every tile and card links to the page that owns
  the figure and reads that page's API (`finance/summary`, `reports/students`, `marketing/overview`), so the home never
  disagrees with it; charts load after the first paint behind a skeleton.
- New tokens `--ss-success-deep` and `--ss-error-deep`: text-strength green and red for figures and chips on tinted
  backgrounds (the plain status colours are too light for small text).

Chart rules (apply to any future chart):

- Shared components only: `DonutChart` (ring with a centre figure and a legend that prints the count and share of every
  slice; `Compact` for short cards) and `MonthBars` (two bars per month on one zero-based scale, built from plain
  elements so it stretches to any width; legend above, newest month bold, screen-reader table). Ranked lists use the existing `bar-row` + `progress-bar` in one hue. No chart library.
- Colour never carries meaning alone: every slice or bar has its label and figure in text, and a hover title.
- Colours are tokens. Two money series: `--ss-main` (in) and `--ss-warn-deep` (out) — the bright accent `--ss-bright` is too
  light on white for a mark. Attendance uses the status colours (present success, late warning, absent error, excused
  slate). Enquiries: open blue, admitted success, not interested orange-deep. Palettes were checked for colour-blind
  separation; the amber "late" slice is the weakest on contrast, which is why its legend row is always shown.
- One axis per chart, at most three gridlines, no gradients or 3-D, and an `InlineEmpty` sentence instead of an empty plot.

### Home pattern — the same design on every home and profile (2026-11-13)

Owner request: "keep the same design in every screen". The admin front desk is now the pattern for every role, built
from shared components (do not hand-roll these again):

- `HomeGreeting` — photo (links to /profile), greeting line, first name as the h1, "Friday 13 November · caption",
  one or two pill actions (`.home-head-actions`, sharing the width on phones).
- `QuickLinks` — up to five shortcut pills (`.quick-links`), a sideways scroller on phones.
- `FilePicker` — the app's file input; use it instead of `InputFile` (same attributes). A phone's file picker puts the
  browser in the background and the live connection drops, so the choice used to be lost; `FilePicker` has the page send
  it again after the reconnect (`ss.resendFiles`). Checked by `upload-after-reconnect.mjs`. Videos, recordings,
  materials and attachments use `UploadBar` instead.
- `UploadBar` — an upload sent by the browser itself (`ss.upload`; the web app's `POST /upload/…` passes the bytes on to
  the API). Shows the file name, a bar, "42% · 12 MB of 40 MB" and *Cancel upload*; the page scrolls to it and the
  screen is kept awake where the device allows. Use a plain `<input type="file">` beside it. Two uses: a form with a
  button (videos, class recordings, materials: `StartAsync`, the form stays open until the upload ends) and
  attachments (doubts, a teacher's assignment files, handed-in work: `For`/`Url`/`Fields`, the files go as soon as
  they are chosen, several one after the other, and the page's Send/Save buttons wait). Small pictures and reports
  keep `FilePicker`.
- `ShortcutTiles` (`ShortcutItem(Label, Href, Icon, Tone)`) — the student home's "Go to": a grid of equal tiles
  (`.go-grid`, three across at every width), each a toned `IconTile` on white over its label (`.go-tile`). Keep to six
  (two full rows) and to short labels; the bottom tabs are not repeated here.
- `MetricStrip` (`MetricStrip.Item(Label, Value, Note, Icon, Href?)`) — one card of numbers split by hairlines; the
  note says what the number counts; cells with a link open where it is managed. Replaces grids of `StatCard`s
  (Reports, exam results, platform overview, Fees). Two columns on phones; an odd last cell spans both.
- `ClassAgenda` — "Coming up"/"Your classes": classes grouped by day, large time, subject-colour bar, title and
  who/how, orange "Live now"/"Next". Options: `ShowTeacher` (off for a teacher's own classes), `ShowStudentCount`,
  `MarkNext` (off for past lists such as "Attendance to mark"), `HrefFor` (e.g. the attendance tab), `ChildContent`
  for the `.next-bar` (Join / Prepare for the next class; the student sees it only while Join is open).
- `NeedsList` (`NeedsList.Item(Count, Text, Href, Warning, Action)`) — count-led rows with a pill action, or the green
  "All caught up" line (`.all-clear`).
- Layout: `.home-main` (1.7fr agenda / 1fr `.home-side`); below 1200 px "Needs you" moves first; one column on phones.

Where it is used: admin, teacher and student homes; Fees; the student profile header (`.person-head`: big avatar,
name, facts caption, "Fees & hours" + "Add classes" pills) and its "Upcoming classes". Page actions in every
`PageHeader` are pills. The teacher and student homes replaced the older next-class cover hero, stat cards and
"daily path" tiles; Progress keeps its attendance ring (a chart, not a header).

### Phone polish (2026-11-15)

Owner request: "make every screen better aligned and easier to use on the phone". Rules added (all in the
"Phone polish" block at the end of `app.css`; tokens unchanged):

- **Lists of people are rows, not cards.** Students and Teachers use `PersonRow` below 1024 px: about five people per
  screen instead of one and a half. Actions are icon buttons (`pencil`, `calendar-plus`, `clock`) with the person's name in
  the accessible label; "Active" is not repeated on every row.
- **Stacked tables are half as tall.** `table.stack-mobile` rows on phones lay labelled cells two-up (label above value);
  the first cell (title) and unlabelled action cells span the card, actions as an even row of buttons. `.kv` detail lists
  stay two columns (label | value).
- **Card and row headers with a `.btn-group`** wrap on phones: title first, then the buttons as one even full-width row.
- **Toolbars and filters fill the width.** `.list-tools` (search + status) and filter rows stretch on phones; report
  filters pair up two per row; the Classes toolbar (`.cal-tools`) is three rows on phones — List/Month + Today, the two
  filters side by side, and the period on a filled strip with 44 px arrows. Long button labels may shorten on phones with
  `.desk-text` (the full text stays in `aria-label`).
- **Tabs never cut labels.** `PillTabs` with four or more tabs scroll sideways on phones (selected tab keeps the gradient);
  `.tabs` bars fade at the end to show there is more.
- **Shell:** below 1024 px content fades into the background above the floating tab bar (no text showing around it while
  scrolling), the bar is solid white, drawer rows and the avatar are 44 px, a breadcrumb shows as one "‹ Back" link
  (the title is already in the app bar), and the install strip is one compact line (the iOS Share steps stay).
- **Participants** are one line each (avatar, name, attendance badge, 44 px remove icon); video actions are a 2×2 grid;
  progress figures are two-up.

Checked with `tests/e2e/puppeteer/mobile-audit.mjs` (every menu screen per role at 375 px, or `AUDIT_WIDTH=768/1440`):
no horizontal overflow, nothing off-screen, touch targets ≥ 44 px apart from checkboxes inside 44 px label rows and
whole-card links.

### Phone type scale, reconnect and integrations (2026-11-15, second pass)

- **Phone type scale (< 768 px):** h1 22, h2 18, h3 15, card titles 16, app-bar title 20, page subtitles 13; buttons and
  inputs 44 px with 14 px text; home greeting name 24, metric numbers 24, shortcut pills 13 px / 44 px. Body text stays
  14 px. Narrow phones (< 390 px) use 12 px page and card padding. Checked at 360 px (common Android width).
- **Reconnect** (`ReconnectModal`): Blazor Server keeps a live connection per page; phones drop it when the screen locks,
  so it must be restored before taps work. Nothing shows for the first 1.2 s (quick reconnects are invisible); then a
  light shimmer sweeps over the page that is still on screen with a thin moving bar at the top — no text, no buttons,
  taps wait. A paused session resumes by itself; when the server no longer has the session the page reloads. Only a real
  offline state shows a small card ("You seem to be offline" · Try again). The server keeps a dropped session 10 minutes.
- **Loading = skeletons.** `LoadingView` (and so every `DataView` loading state) draws shimmering placeholders shaped like
  the content (`Skeleton`: `list` rows with avatar + two lines, `page` header + cards, `block` for video) instead of a
  spinner. Classes `sk-wrap`, `sk`, `sk-row`, `sk-line`, `sk-card`; motion stops under reduced motion.
- **Settings ▸ Integrations** (admin only): three cards — Email (SMTP), SMS (Twilio / MSG91), Online payments (Razorpay /
  Stripe) — each with an icon tile, a status chip (Off · On · not tested · working · last test failed, text not colour
  alone), a plain note on what the connection is used for, the form (secret boxes say "Saved — leave blank to keep"),
  Save, and a real test (send test email / SMS, verify keys) whose answer shows as a green or red line with the time.
  Provider choice uses `Segmented`. **General** has region presets: "India · ₹ INR" / "UAE · AED" set country, currency
  and time zone together. Rupee amounts read "₹1,00,000" (Indian grouping) via `Money.Format`.

### Hours, pay, subjects and the default catalogue (2026-11-16)

Owner notes: every module shows attendance and hours attended / missed for students and teachers; each teacher and each
student has their own rate per hour; syllabi are NCERT, State (Kerala SCERT) and ICSE.

- **Teacher profile** (`/teachers/{id}`, teachers see their own at `/teacher/profile`, menu *Classes ▸ My hours & pay*):
  the same person header as the student profile, About (subjects, qualifications, experience, languages, contact),
  `HoursPanel`, the students they teach as `PersonRow`s (class · subjects, classes and hours together, next class),
  `TeacherPayPanel` and `PersonCalendar`. Teachers list rows open the profile; the pencil opens the edit dialog
  (`/admin/teachers?edit={id}` from the profile).
- **`HoursPanel`** (shared): "Attendance & hours" with a This month / All time `Segmented`; a `MetricStrip` of
  Classes attended/taught, Missed, Not marked yet / To mark, Coming up — each with hours and what it counts — then
  Present/Late/Absent/Excused badges. Student missed = absent or cancelled "student absent"; teacher missed = cancelled
  "teacher absent".
- **`PersonCalendar`** (shared): `MonthGrid` with month arrows; opens on today's classes, "Whole month" lists all.
- **Student profile** adds `HoursPanel` + "Subjects & teachers" (teacher of each subject, classes and hours) + the calendar;
  Fees shows the student's rate per hour (Set / Change) and Sell hours pre-fills price = hours × rate ("30 h × ₹400 =
  ₹12,000") until the admin types another price.
- **`TeacherPayPanel`**: rate per hour (rate history when it changed), `MetricStrip` This month · Earned to date · Paid ·
  Still to pay (or Paid in advance), a warning for classes before the first rate, payments list (struck through when
  removed, with the reason), Record payment (amount defaults to what is owed, period, `MethodPicker`), Remove (reason).
- **Cancel class** asks *why*: Teacher absent / Student absent / Holiday / Other reason (`.pick` chips, the help line says
  whose missed hours it counts as).
- **Subjects** (`/admin/subjects`, *Learning ▸ Subjects*): grouped by class · syllabus; teachers, students, classes, hours
  and fee value (hours × each student's rate); "In use" / "Whole catalogue" switch so the 226 catalogue subjects do not bury
  the ones in use.
- **Academics**: "Load default catalogue" strip and syllabus/class filters; the course form has a Syllabus field.
- **Admission**: after class + syllabus, "Subjects in Class 10 · NCERT" as `.pick` chips, then the centre's own subjects.
- **Reports**: money strip (Hours taught, Fees collected, Salary paid, Pending fees, Salary owed — admins), teacher table
  with hours taught/missed and earned, and a Subjects table. **Admin home** metric strip adds Subjects (being studied)
  and Hours taught (this month).

### Admission subjects from the chosen class; subjects add/edit/remove (2026-11-17)

- **Admit a student**: step 2 asks Class * and Syllabus * first; step 3 then shows only "Subjects in Class 7 · Kerala"
  as a compact tick list (`.admit-check-list`, one row per subject; chips took too much room on phones). No edit or
  remove here; **Add a subject to …** at the end adds it to that class (creating the class course if needed) and ticks it.
  Changing class or syllabus drops ticks from the old class.
- **Learning ▸ Subjects**: **Add subject** (class + syllabus + name; code automatic) and per-row **Edit** (rename) and
  **Remove** (refused with the reason while in use).

### Academics by syllabus; Students by class (2026-11-17)

- **Courses & subjects** tab: pick a syllabus (`.pick` chips, plus "Other courses" for anything without a syllabus),
  then a class (chip row; scrolls sideways on phones and keeps the chosen class in view; classes without a course are
  dimmed). Only that class's subjects are listed, each with Edit · Teacher · Chapter · Remove.
- **Add subject** asks syllabus → class → name, pre-filled from the chips. *Kind* and *Choice group* are no longer shown
  (not needed for a tuition centre; existing values are kept on edit).
- "Default catalogue" is now a closed **Standard syllabi and classes** section explaining what it is (NCERT, Kerala
  State and ICSE, Classes 1–12, usual subjects, the current year) with **Check the standard list** (adds only what is
  missing, tidies names).
- **Reports ▸ Students by class** (`/admin/student-numbers`, admins only): academic-year select, syllabus metric strip,
  class × syllabus grid with totals (desktop/tablet) or one row per class with the syllabus split underneath (phones),
  and a by-year list. Counts active students; "Not set" rows show students missing a class, syllabus or year.

### Academics: edit, remove and automatic codes (2026-11-17)

- Tabs: Courses & subjects · Syllabi · Academic years · **Classes** (was "Grades"). Every course, subject, syllabus, year
  and class has **Edit** and **Remove** (`.danger-text`); Remove opens a confirm sheet ("Keep it" / "Remove") and is
  refused with a plain reason when something still uses the entry ("Still used by 8 students, 4 courses and 1 exam").
- Codes are never typed: new syllabi, courses and subjects get one automatically (NCERT / KERALA / ICSE, `NCERT-C5`,
  `NCERT-C5-MATH`, initials otherwise); edit dialogs show the code read-only (`.code-ro`). New classes need only a
  name; their order follows the class number.
- "Load default catalogue" also tidies names: classes recognised as 1–12 become "Class N" in order, and NCERT /
  Kerala / ICSE syllabi get their standard names (records keep their ids, so students stay linked).

### Phone app feel: full titles, no zoom, press feedback (2026-11-17)

- **App bar title** (< 1024 px) takes the free width and may use two lines; titles over 15 characters step down to 18 px
  and over 26 to 16 px on phones (`TitleFit` in `MainLayout`), so "Class change requests" shows in full instead of "…".
- Fields are 16 px on phones so iPhone Safari never zooms in on focus.
- Touch screens: no grey tap flash; buttons, chips, tabs and list rows give a quick press feedback (scale .97–.98,
  off with reduced motion). The bar respects the notch/status bar in the installed app (`safe-area-inset-top`).

### Show/hide passwords, 6-character passwords, student's teachers and class change requests (2026-11-17)

- **Passwords**: every password or secret box uses `PasswordInput` — an eye button (`.pw-toggle`, a real toggle with
  "Show password" / "Hide password") that keeps focus; sign-in keeps its own (static page). Change password says "At least
  6 characters"; the server needs 6+ characters and refuses the most common passwords and the person's email name.
- **Student home ▸ Your teachers** (`MyTeachersCard`, top of the side column): each teacher with the subjects they teach
  the student and "Next: Tomorrow · 4:00 PM". Opening one lists the upcoming classes (the next one highlighted) with
  **Postpone** and **Reschedule**; a sent request shows "Asked to postpone" / "Asked to move to …" with Withdraw.
- **Request dialog**: postpone = reason only (the teacher picks the time); reschedule = new date + time (in the class's
  time zone) + reason.
- **Class change requests** (`/class-requests`, Classes menu for admins and teachers; teacher home "Needs you" shows the
  count): one card per request — booked time, what the student asks, reason — with new date/time pre-filled (the
  student's suggestion, or the same time a week later), an optional note, **Accept and move** / **Keep as booked**.

### Classes must fit the hours; "Add hours"; no payment screens this phase (2026-11-17)

- **Hours rule** (owner decision): a student can be booked only for classes their prepaid hours cover. Free = hours added
  − used (attended) − already booked (not yet marked). Checked on the server for new classes, weekly plans, adding a
  student to a class and making a class longer (409 `hours_exceeded` with the numbers).
- **Add classes**: the summary card shows "Uses 7.5 h of Hiro's 195.5 h free hours" when it fits. When it does not, a red
  status — "No hours added yet" or "Only 1.5 h free · 1.5 h left, 0 h booked · these 4 classes need 3 h" — with
  **Book only the first N classes** (leaves out the later dates) and **Add hours** (to the student's Fees section);
  Create stays disabled, and the phone bar reads "Only 1.5 h free · Add hours or book fewer classes".
- Wording: packages are **added**, never "sold" (Add hours button and dialog, "5 h added." toast, empty states).
- **Online payment**: no payment screens this phase — no Payment link button, no link option in Automations, no
  payments badge. The gateway connection stays in Settings ▸ Integrations for the parents module later.

### Automations, salaries, receipts and progress reports (2026-11-17)

Owner request: automate the reminders, money follow-up and reports. Nothing automatic changes money, attendance or
classes; it reminds, alerts and prepares, and people decide.

- **Settings ▸ Automations** (`AutomationsPanel`): four cards (Classes, Fees & salaries, Reports, Teaching & alerts), each
  automation one `AutoToggle` row — title, one-line description, a real checkbox styled as a switch (`role="switch"`,
  the whole row is the label). Its settings (time, days, hours, "Also SMS the family") open in a filled box under it
  while it is on. SMS switches are disabled with an orange hint until SMS is connected; a strip on top shows Email / SMS
  / Online payments on/off. A sticky "Save automations" and a log of automated SMS (masked numbers, status, reason).
- **Fees ▸ Salaries** (`/admin/salaries`): month switcher, `MetricStrip` (hours, earned, paid, to pay now), one row per
  teacher with Earned / Paid / To pay and **Mark paid** (method picker) → opens the printable slip.
- **Receipts and slips** (`/receipts/{id}`, `/salary-slips/{teacher}/{id}`): one printable card (`.doc`), "Print or save
  as PDF" uses the browser; print styles hide the shell. Linked from each payment (Fees tab, teacher pay) and from the
  "Payment received" notification. Removed payments still print, marked.
- **Payment link** (server only this phase; no button): payments are recorded only when the gateway confirms (webhook or
  15-minute check). `/payment-done` is a public thank-you page that records nothing.
- **Progress reports** (`/progress-reports`, admins and teachers; menu Reports / Teaching): "To send / Sent / Skipped"
  `Segmented`; each card shows attended of booked, hours, hours left and average marks, a remark box, Skip / Send.
  A sent card has **Open to print**. **The report as a page** (`/progress/reports/{id}`, 2026-12-29): the document
  layout of receipts and slips (`.doc card`, `.doc-head`, `.doc-grid`, the `.pr-figures` strip, *Teacher's remark*,
  a footer with the sent date), Back and *Print or save as PDF* above it (`no-print`); print shows the report alone.
  A document page has no `PageHeader`, so it sets the phone app-bar title itself (`ShellState.SetTitle`). Students
  reach it from **My progress ▸ Monthly reports** (`.report-list` of `.report-row` links: month, attended, average,
  teacher) and from the notification. A linked parent opens the same page from the family home (`/parent`). Below the figures:
  one muted line for the month before, then **What we covered** (`.doc-covered`: date · subject, the teacher's words,
  homework) from the month's shared class reports; the section is left out when there are none.
- **Class report** (class page ▸ *Class report* tab, `ReportTab`): a status badge (Not written yet / Draft / Shared),
  three short textareas and *How did it go?* as a `Choice` (pills on desktop, dropdown on phones; only for a class
  with one student). Buttons last: *Save draft* + *Share with student*, or once shared *Stop sharing* + *Save changes*.
  Readers see `ClassReportView` (`.class-report`: icon label, then plain text with line breaks kept), on the student's
  class page as the first content section (`#report`). Words for how it went: Understood well / Getting there / Needs
  more practice (green / blue / orange badge). A failed save never clears the form: the required answer shows a field
  message; only a conflict shows a warning with *Load the latest*. The student home shows **Homework from your last
  class** (`.home-homework`) when the latest shared report of the last week set some.
- **Holidays**: adding a holiday opens "Classes on <day>" with **Move each to the next free day** or **Cancel all**
  (reason Holiday); classes that cannot move are listed. Every holiday row also has "Classes that day".
- Menu: Fees became a group (Fees due, Salaries); Reports a group (Reports, Progress reports).

### Admin delete and fee plans (2026-11-23)

- **Delete a student / teacher**: "Delete" (ghost button, `.danger-text`, `trash` icon) in the Edit dialog of
  `/admin/students` and `/admin/teachers` opens `RemovePersonDialog` (`Pages/Admin`), which explains the outcome before
  the red **Delete student/teacher** button. The toast says whether they were deleted for good or archived. Both lists
  default to "Current (not archived)"; the status filter's **Archived** option finds deleted people (set Active to restore).
- **Fees ▸ Fee plans** (`/admin/fee-plans`; menu Fees: Fees due, Fee plans, Salaries): one row per plan with name, for
  whom (class · syllabus or "Any student"), Hours / Price / Per hour (`.salary-figures`), edit and delete icons; rows wrap
  to name + icons over the figures below 768 px. Add/edit dialog: hour pills, price with live "per hour", optional name,
  class, syllabus, notes, "Offer this plan" check.
- **Add hours** (student ▸ Fees & hours) shows "Fee plan" pills (only plans that fit the student) above the hour pills;
  a pick fills hours and price. Each active package has **Edit** (hours, price, start, pay-by, name, notes).
- **Teacher salary**: Rate history lists every rate with a remove (`trash`) button for admins.
- New icon: `trash`.
- **Edit / delete everywhere else**: Academics ▸ chapters get rename (pencil) and remove (trash) `icon-btn-sm` buttons (36 px,
  44 px on phones); topics are removable chips whose text renames them; terms have edit/remove beside each term.
  Settings ▸ Holidays rows have Edit (loads into the add row, "Save holiday") and Remove. Announcements show edit/delete
  icons to the admin and to their author. Assignment and exam pages have a ghost **Delete** (refused once students took
  part, with the reason); doubts have an admin-only **Delete**. Every delete asks first in a `Modal` with a red button.
- **Edit added 2026-11-24**: School results (Edit reopens the dialog; "Current: <file>" until a new scan replaces it),
  Goals & observations (Edit fills the form under the list; the button becomes "Save changes"), class Materials (Edit
  dialog: title, description, link). Fees due shows former students who still owe money with their status badge
  (e.g. Archived) instead of an hours badge.

### Finance and people who left (2026-11-24)

- **Fees ▸ Finance** (`/admin/finance`; menu Fees: Fees due, Fee plans, Salaries, Finance): `PageHeader` with **Add expense**;
  a period card (`Segmented` Month | Year with prev/next); `MetricStrip` Income / Salaries paid / Expenses / Profit (or
  Loss, with "income − salaries − expenses · x% of income"); a caption linking today's fees to collect and salaries to pay;
  `.grid.grid-2` with "Where the money went" (`FinanceBar` rows, share of all money paid out) and "Last 12 months"
  (`table.stack-mobile`, loss in `--ss-warn-deep`); "Money in & out" (`PillTabs` All/Income/Salaries/Expenses; date,
  who/what, +green/−orange amount, edit/delete icons on expenses); then "People who left".
- **Expense dialog**: category pills, amount, date, what it was for, paid to, `MethodPicker`.
- **People who left** (`FormerBalances`, on Fees and Finance): totals strip (students owe / owed to teachers / teachers owe),
  then rows like `FeesDueList` with the person's status badge. Fees' main list and the dashboard card show active students only.

### HR & accounts (2026-12-22)

- **Menu.** HR & accounts role: Dashboard · Money in (Fees due, Finance) · Payouts (Salaries, Expenses, Commissions, Ad spend) ·
  People (Attendance, Leave, My leave). Phone tabs: Home · Fees · Salaries · Leave. Admin: a "HR & accounts" group
  (Overview, Attendance, Leave, Expenses, Commissions, Ad spend, Team). Teachers and marketing get "My leave".
- **Home (`/hr`).** Two `MetricStrip`s: this month received and paid (fees, salaries, other expenses with ads and
  commissions named, profit or loss) and open today (fees to collect, salaries, commissions, leave to answer); every cell
  links to its list. Then "Away today".
- **Shared money pages.** Fees, Salaries and Finance are the admin's pages, opened to the role; a person's name links
  through `MoneyLinks` to the profile for admins and to the money-only page for HR & accounts (`HrPerson`: the
  `StudentFeesPanel` or `TeacherPayPanel` under a name, code and class — nothing else).
- **Expenses (`/hr/expenses`, owner request 2026-12-22).** One list of every running cost for the admin (HR & accounts ▸
  Expenses) and the role (Payouts ▸ Expenses): period, totals, by-category bars (a bar filters the list), search /
  category / sort, a `table.stack-mobile` with Edit and Delete on every row, and "Office staff pay" added up per name.
  `ExpenseDialog` (add / edit form + delete confirmation) is the one expense dialog, shared with Finance and the ad
  spend entries. A commission payment row links to Commissions instead of being edited.
- **Add, edit, delete everywhere.** Every accounts and HR entry has all three for both roles: expenses, staff pay, ad
  spend entries (Ad spend ▸ Entries), commissions (Edit while "To pay"; Delete for one added by hand; an automatic one is
  cancelled), leave (Edit, Cancel, Delete; own request editable under My leave while waiting). Delete always asks first
  with `ConfirmDialog`.
- **Leave.** `LeaveForm` is shared by "Ask for leave" (own) and "Record leave" (office). Status badges: Waiting amber,
  Approved green, Refused red, Cancelled slate. A teacher's row shows how many classes are still booked on those days.
- **Attendance.** One month, `PillTabs` Teachers / Students / Office staff, each a `table.stack-mobile` with a caption
  that defines every column (no percentages: "attended 7 of 9").
- **Commissions.** `MetricStrip`, `PillTabs` To pay / Waiting / Paid / All, then "Rules for admissions" per marketing
  person. Pay opens a small dialog with `MethodPicker`; a paid commission offers "Undo payment".

### Play & learn (2026-12-22)

- **Menu.** Student: "Play & learn" (`/play`, icon `puzzle`) and a dashboard shortcut. Teacher (Teaching) and admin
  (Learning): "Play & learn" → `/play/manage`.
- **Hub (`/play`).** `MetricStrip` (Stars · Today · Streak · Badges), then `.play-tiles` of `.play-tile` cards: brain
  questions (always open) and games (with the minutes left today), badges (`.play-badges`) and this week's leaderboard
  (`.leaders`). Stars are drawn with `.stars` + the `star` icon; new icons: `star`, `trophy`, `puzzle`, `gift`, `flame`.
- **Game screens** share `GamePage` (level from `?level=`, lock state, 45 s heartbeat) and `GameHead` (title, level
  `Segmented` in `.play-head`/`.play-levels`, today's stars). The board sits in `.card.play-board`; when games are
  locked `PlayLock` replaces it. Boards are grids of real buttons with spoken labels (`.sudoku` + `.numpad`,
  `.wordgrid` + `.wordlist`, `.guess-rows`, `.chess`): everything works by tap or keyboard, nothing needs dragging.
  Chess squares stay square (fixed grid rows) and are ≥ 36 px on a 375 px phone.
- **Brain question (`/play/brain/{id}`).** One card: story, optional video (`.play-video`, YouTube inside the page via
  youtube-nocookie, other links open in a new tab), questions as `.play-q` fieldsets marked right/wrong, hint and
  "Show the answer" (after three tries) as secondary actions.
- **Manage (`/play/manage`).** `PillTabs`: Questions · Students · Prizes · Rules (the last two admin only). Tables use
  `stack-mobile`; add/edit in a `Modal`, delete in `ConfirmDialog`.
- Colours are brand tokens only; no game has its own palette.

### Families: parent home, ratings and requests (owner decision 2026-12-29)

- **Navigation.** A parent's side menu is flat: Home (`/parent`), Announcements, Notifications, Profile. On phones the
  four tabs are Home, News, Alerts, Profile. No Messages icon in the app bar. Admins get **People ▸ Parents** and
  **People ▸ Family requests**; students get **My teachers** (`/my-teachers`).
- **Parent home** uses the home pattern (`.home-main`: a wide column and a side column that stack on phones): the
  child's name (`.family-child`, with a `Choice` to switch when there are several children), Next classes
  (`.family-classes`, date and time in the parent's zone, never a Join button), After each class (`.family-reports` of
  `ClassReportView` rows), Chapters, Monthly reports (`.report-list`), Hours and fees and Attendance (`.family-money`
  stat tiles), then Teachers.
- **`FamilyTeachers`** (parent home and `/my-teachers`): one row per teacher with Rate, Ask to meet (parents only) and
  Ask for another teacher, then "What you asked the centre" with a status `Badge` and the centre's answer. Rating is a
  dialog with five 48 px star buttons (`.rating`, `.rating-star`, `aria-pressed`, labelled "1 star" … "5 stars"); this
  is not the Play & learn `.stars` counter. Say who reads it ("Only the centre's admin reads this").
- **`ChapterProgress`**: a `stack-mobile` table (chapter, classes, last class, how it went, quick check) with one muted
  line saying where the figures come from. No percentage and no progress bar: the count is of classes, not of a syllabus.
- **`ParentAccountsPanel`** (student page and People ▸ Parents): table of parents with a "Can sign in / Switched off"
  badge; Add a parent → `TempPasswordDialog`. On admission the parent's one-time password follows the student's.
- **Class report form**: chapter is a plain select ("Not a syllabus chapter" first); the quick check is two small number
  fields in one `fieldset.quick-check` ("right" / "out of"), offered only for a class with one student.
- **Family desk** (`/admin/family`): `PillTabs` Requests / Teacher ratings; the answer dialog uses `Choice` for the
  decision and asks for the meeting day and time only when agreeing to a meeting.

### Marketing (2026-11-24)

- **Menu**: admins get a "Marketing" group (Overview, Leads, Follow-ups, Campaigns, Team); the marketing role's own menu
  and four phone tabs are Dashboard/Home, Leads, Follow-ups, Campaigns. The Messages shortcut is hidden for that role.
- **Overview** (`/marketing`): period card (Month | Year) → `MetricStrip` (Leads, Calls made + answer rate, Admitted +
  conversion, Spent + cost per lead; each with the change from the period before) → "To do today" (follow-up counts and
  the due list) beside "Pipeline" (status bars, each links to the list) → "Where leads come from" beside "Campaigns in
  this period" → "Team" table → "Day by day" (`.mk-days`: blue = leads, orange = calls, with a text summary).
- **Leads / Follow-ups** (`/marketing/leads`, `/marketing/follow-ups`): `.lead-tools` (search + status, source, campaign,
  assignee, follow-up, sort), `table.stack-mobile`, per-row **Log call** and edit, `Pager`, Export CSV. Overdue days use
  `.lead-overdue` (orange-deep + the word "overdue").
- **Lead page**: "Where it stands" (status pills = one-tap move, follow-up day, assignee, admin-only link to the student),
  "Calls and contacts" log, "About the enquiry" facts. Shared dialogs: `LeadDialog`, `ContactDialog`.
- **Campaigns**: table with spent/budget, leads, admitted, cost per lead; add/edit dialog with channel pills.
- **Team** (admin): accounts table, add (one-time password dialog), edit (name, can sign in), reset password, delete.
- Status colours: `StatusStyles.For(LeadStatus)` and `For(CampaignStatus)`; labels from `MarketingLabels`.
- **Additions (same day)**: campaign **Spend** dialog (amount, day, what for, `MethodPicker`, list with remove) — spend is
  an expense, so the campaign form has no "spent" field; Leads **Import** dialog (paste rows → result with skipped lines);
  lead form shows trial day/time/notes when the status is "Trial booked" and "Referred by" when the source is Referral;
  overview adds a website-enquiries notice, "Trial classes coming up", "Who referred them" pills and "done of target" in
  the Team table; Team page adds target fields and the **Website enquiry form** card (on/off + address).
- **Public enquiry form** (`/enquire/{code}`, no sign-in): `AuthLayout`, a plain form post like sign-in, five fields, a
  hidden honeypot (`.hp-field`), thank-you and error states. Shown only while switched on.
- **Student status "On hold"** (amber badge): in the student status filter and edit form only (not offered for teachers).
- `.table-wrap` is `position: relative` so `.sr-only` labels in row buttons cannot make the page scroll sideways.

### Phone polish: dropdown lists instead of rows of buttons (owner request 2026-11-24)

- **`Choice<TValue>`** (`Components/Shared`): one choice from a short list. Pills (`.pick-group`) from 768 px up; a native
  dropdown list (`select.choice-select`) on phones. Only one is displayed. Used by `MethodPicker` (paid by), expense
  category, lead source, campaign channel, contact kind and outcome, and the lead's "Move to" status. New single-choice
  groups should use it rather than hand-written pills. Multi-select groups (teacher subjects, class days) stay pills.
- **Page actions on phones**: the primary button takes a full-width row first; the other actions share the next row equally.
- **Filters on phones**: search on its own row, dropdown lists two per row.
- **Dialogs on phones**: stacked full-width actions with the main one first.
- **Toasts** never take taps (only their close button does), so a message cannot block the button under it.

### Shared pieces added in the optimisation pass (2026-11-24)

- **`ConfirmDialog`** (`Components/Shared`): the "are you sure?" before a delete — title, what will happen, "Keep it" and
  one red button. Use it for every new delete instead of a hand-written `Modal`.
- **`PeriodSwitcher`** (`Components/Shared`): Month | Year (| Dates with `AllowDates`) with previous/next; the parent keeps
  the dates and reloads in `Changed`. Used by Finance and the Marketing overview. Names and "▲ 12% vs before" text come
  from `Periods` in `UiServices.cs`.
- On phones, money bars, month links and "see all" links are at least 44 px tall.
- Layout audit: `tests/e2e/puppeteer/mobile-audit.mjs` covers 64 screens for the three main roles; run it with
  `AUDIT_WIDTH=360|768|1024|1280` after layout changes.

### Salaries and Finance, connected (2026-11-24, second pass)

- **One salary dialog** (`SalaryPaymentDialog`) everywhere: Fees ▸ Salaries ("Add salary payment" and each row's **Pay**),
  the teacher's Salary card ("Record payment") and Finance ("Record salary"). Shows what is still owed / paid in advance
  and fills it in; any amount is allowed (advance, part, fixed salary).
- **Salaries**: header actions "In Finance" + "Add salary payment"; list tools (search, sort, "Only with something to pay");
  rows link to the teacher's `#pay`. The list uses `.plist.plist-always` (it was hidden at ≥ 1024 px before).
- **Teacher page**: the Salary card sits directly under "About"; a "Salary" header button jumps to it.
- **Finance** layout, top to bottom: period (`Segmented` Month / Year / Dates) → four totals as toggle buttons
  (`.finance-kpis`, pressed = filtering the transactions) with the change from the period before → "Where the money went"
  (each bar filters) and "Last 12 months" (each month opens) → **Transactions** (search, category, sort, `PillTabs` with
  counts, filtered In/Out/Net line, `Pager`, receipt/slip/edit/delete per line, Export CSV) → "People who left".
  Links can preset it: `/admin/finance?kind=Salary&from=…&to=…` (used by Salaries and Reports).
- Labels for payment methods, expense categories and line kinds come from `FinanceLabels` (Contracts) only.

### Easy adding and one-tap attendance (2026-11-16)

Owner request: adding classes, teachers and students, and marking attendance after a class, must be very easy.

- **Quick attendance** (`QuickAttendance`, shared): one card per finished class on teacher Home ("Mark attendance", first 3)
  and Tasks (all). Each student row has a Present / Late / Absent segmented control (`.qa-mark`, coloured green / amber /
  red when chosen, 44 px on phones). One student: the tap saves. Several: "All present", change who was not, "Save
  attendance". The card leaves the list once saved. "Open" goes to the class page for Excused, notes and corrections.
- **Add a class** (Academics, primary button): choose Class + Syllabus → that class's usual subjects appear as ticked
  `.pick` chips (existing ones shown fixed), add a custom subject by typing + Enter, one save ("Create with 6 subjects" /
  "Add 1 subject" / "Nothing new to add"). "Other kind of course…" opens the full course form.
- **Add teacher**: name, email, phone, *Pay per hour* (optional), then subjects as chips by name — a tap gives the subject
  for every class, a partly-given subject shows `aria-pressed="mixed"` with "· 1 of 22". A "Find a subject" box appears
  when there are more than 12. "Only some classes?" (one class at a time) and "More details" (code, time zone,
  qualifications, experience, about) are collapsed `details.planner-optional`; editing opens More details when it has data.
- **Admit a student**: 1 Student (name, email, phone, *Fee per hour*; code and time zone pre-filled under a collapsed line),
  2 Class, 3 Tuition subjects. Parent / guardian, Last school result and Joining & goal are collapsed cards
  (`details.admit-optional`, "+" / "−").
- Rates typed while adding are saved right after the person is created (`PUT teachers/{id}/pay/rate`,
  `PUT students/{id}/rate`); if that second call fails the person still exists and the error toast says so.

### One screen per job, scoped by role (2026-11-13)

Admins and teachers use the same page for the same job; the role only hides actions. `/teacher/students` is the admin
Students table (no Edit / Admit, only the students they teach); `/students/{id}` is one profile for both (Fees, Tuition
subjects editing and parent phone numbers are admin-only). Teacher subject pickers list only the teacher's own subjects
(`?mine=true`) and show "No subjects on your profile yet. Ask the admin…" when empty.

