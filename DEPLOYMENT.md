# Deployment guide

Student Sync ships as two stateless ASP.NET Core containers (API, Web) plus PostgreSQL 18 and private file storage. Nothing here has been deployed publicly; this is the preparation for doing so.

## Images

```bash
docker build -f src/StudentSync.Api/Dockerfile -t studentsync-api .
docker build -f src/StudentSync.Web/Dockerfile -t studentsync-web .
```

Both listen on port 8080 as a non-root user. Put them behind a TLS-terminating reverse proxy or load balancer (HTTPS only; the web cookie is `Secure` outside Development). The web app needs sticky sessions or Azure SignalR/Redis backplane when scaled out (Blazor Server circuits).

## Configuration (environment variables)

| Setting | API | Web | Notes |
|---|---|---|---|
| `ConnectionStrings__Default` | ✓ | | PostgreSQL 18 (Npgsql format: `Host=…;Port=5432;Database=StudentSync;Username=…;Password=…`); use the app's own login (owner of the database, not a superuser); add `SSL Mode=Require` when the database is on another host |
| `Jwt__SigningKey` | ✓ | | ≥32 random chars from a secret manager; rotating it signs everyone out |
| `Jwt__AccessTokenMinutes`, `Jwt__RefreshTokenDays` | ✓ | | defaults 15 / 30 |
| `Database__MigrateOnStartup` | ✓ | | `false` in production — run `dotnet StudentSync.Api.dll migrate` as a release step |
| `Jobs__Mode` | ✓ | | `Hangfire` (default) or `Inline`: no Hangfire server or tables; enqueued jobs run in-process, delayed and recurring jobs do not run. Only for tests and the free demo environment below |
| `Storage__Local__LocalRootPath` | ✓ | | Use a mounted volume; for multiple nodes implement `IFileStorage` on S3/Azure Blob |
| `DataProtection__KeysPath` | ✓ | ✓ | Shared, persistent location (protects file links and auth cookies) |
| `Email__Smtp__Host`, `Port`, `UseStartTls`, `Username`, `Password`, `FromAddress` | ✓ | | Without a host, email is recorded as "not configured" |
| `Push__Vapid__PublicKey`, `Push__Vapid__PrivateKey`, `Push__Vapid__Subject` | ✓ | | Notifications on phones and computers (Web Push). Make the pair once with `dotnet StudentSync.Api.dll push-keys` and keep it for good: every device is subscribed to this public key, so a new pair silently ends all subscriptions until each person opens the app again. The private key is a secret. `Subject` is optional when `App__WebBaseUrl` or `Cors__Origins__0` is an https address (it is used), else `mailto:someone@your-domain`. Without the pair, notifications stay inside the app and by email. The API needs outbound HTTPS to `fcm.googleapis.com`, `*.push.apple.com`, `*.push.services.mozilla.com` and `*.notify.windows.com`; the web app must be served over HTTPS |
| `Ai__Anthropic__ApiKey`, `Ai__Anthropic__Model` | ✓ | | Optional, paid. Model defaults to `claude-opus-5-5` |
| `Cors__Origins__0…` | ✓ | | Only needed for browser clients calling the API directly |
| `Api__BaseUrl` | | ✓ | Internal URL of the API |
| `Api__PublicBaseUrl` | | ✓ | Public URL of the API (used for short-lived file/recording links) |
| `Sessions__StorePath` | | ✓ | Directory for signed-in sessions (tokens per session, encrypted with the Data Protection keys); the web image sets `/app/sessions`. Mount a persistent volume so restarts and redeploys keep people signed in. Empty = in memory (everyone is signed out on restart). One web node only; several nodes need a shared cache (Redis / PostgreSQL) |
| `Sessions__PersistentDays` | | ✓ | How long *Keep me signed in* lasts, sliding (default 30). Keep it at or below `Jwt__RefreshTokenDays` |
| `ASPNETCORE_ENVIRONMENT` | ✓ | ✓ | `Production` (demo seeding and the Hangfire dashboard are disabled outside Development) |

## Release procedure

1. Back up the database.
2. `docker run … studentsync-api migrate` (applies EF migrations and reference data; idempotent).

**First release only: create the institute and its first administrator.** No account exists on a new database and there is no self-registration, so run this once (it migrates first, and is refused as soon as any institution exists):

```bash
docker run … studentsync-api create-institution --name "<institute name>" --code <sign-in code> \
  --time-zone <IANA id, e.g. Asia/Dubai> --country <ISO-2> --currency <ISO-3> --admin-email <email> [--admin-name "<full name>"]
```

It prints a generated temporary password once; the administrator must change it at first sign-in. To choose the temporary password yourself, set the environment variable `Bootstrap__AdminPassword` for that run (never a command-line argument). One that does not meet the password policy is refused unless `--allow-weak-temporary-password` is passed; it still has to be changed at first sign-in. Name, country, time zone and currency can be edited later under *Settings*.
3. Deploy API, then Web. Check `GET /health/ready` (database) and `/health/live`.
4. Smoke test sign-in and a dashboard per role.

## Operations

* **Logs:** structured Serilog to stdout (no passwords, tokens or note/transcript content). Ship to your log platform.
* **Health:** `/health/live` (process) and `/health/ready` (database) on the API; `/health/live` on Web.
* **Background jobs:** Hangfire tables live in the `hangfire` schema of the same database. Recurring jobs are registered at API start-up.
* **Error monitoring:** hook an OpenTelemetry/Sentry/Application Insights exporter into Serilog (not configured by default).
* **Backups:** `pg_dump -Fc` (or a managed service's point-in-time recovery), plus the file storage volume and Data Protection keys. Restore drills should restore all three together. The free environment below has a nightly backup script; see there for restore steps.

## Production readiness checklist

- [ ] Secrets in a secret manager; `.env` never used in production
- [ ] HTTPS enforced at the edge; HSTS on
- [ ] `IFileStorage` on durable object storage with encryption at rest; malware scanning on upload
- [ ] Data Protection keys persisted and backed up
- [ ] SMTP provider with SPF/DKIM for the sending domain
- [ ] Decide on push provider (FCM/APNs) and add credentials
- [ ] Review recording/AI consent wording and retention with your privacy counsel for each jurisdiction
- [ ] Load test the web tier (Blazor Server circuits) and size SignalR
- [ ] Run the full test suites against the target environment
- [ ] Backup and restore drill completed

## Railway (live since 2027-01-01)

The site runs in the Railway project `bellmates`; the Oracle environment below is the stopped fallback. Files in
`deploy/railway/`.

| Service | What | Notes |
|---|---|---|
| `Postgres` | PostgreSQL 18 | Private network only. For maintenance open a temporary address (`railway tcp-proxy -s Postgres create --port 5432`) and delete it afterwards. |
| `api` | `src/StudentSync.Api/Dockerfile` | Volume at `/data` (uploaded files, keys). Same settings as `api.env`, connection string built from the `Postgres` variables. |
| `web` | `src/StudentSync.Web/Dockerfile` | Volume at `/data` (keys, sessions). `Api__BaseUrl=http://api.railway.internal:8080/`. |
| `proxy` | Caddy, `Dockerfile.caddy` + `Caddyfile` | The only public service: holds `*.bellmates.org` and applies the same host rules as the Oracle Caddyfile. The website's address is `https://www.bellmates.org` (`LANDING_HOST`). |
| `backup` | `Dockerfile.backup` + `backup.sh` | The database, at 21:30 UTC. See below. |

Each service names its Dockerfile in `RAILWAY_DOCKERFILE_PATH` and builds from the repository root; the ones with a
volume set `RAILWAY_RUN_UID=0`. Deploy: `railway up -s <api|web|proxy|backup> --ci` from the repository root.

**Backups.** `backup.sh` takes a custom-format `pg_dump` over the private network, checks it with `pg_restore --list`
and uploads it off Railway through `BACKUP_PAR_URL` (the write-only Object Storage link also used by the Oracle
script; it expires 2027-11-15): `railway-db-<Weekday>.dump` (a rolling 7 days) and, on the 1st,
`railway-db-month-<MM>.dump` (a rolling 12 months). Run one now with `railway cron run -s backup --yes`; see runs
with `railway cron list -s backup`. Restore into an empty database with `pg_restore --no-owner -d <database> <file>`.
Uploaded files live on the `api` volume, which only the API can read, so the API sends them itself: the nightly job
`files-backup` (21:45 UTC) packs the storage folder into one archive and uploads it through `Backup__FilesUploadUrl`
(the same link) as `railway-files-<Weekday>.tar.gz`, a rolling 7 days, so a file deleted in the app is gone from the
copies a week later. Each night sends the whole folder (at most the volume's size). On demand:
`StudentSync.Api backup-files`. Restore: unpack the archive into the storage folder (`tar -xzf`).

**The visitor's address.** Railway's edge puts the visitor's address in `X-Real-IP`; the proxy replaces
`X-Forwarded-For` with that one value (`(to)` in `deploy/railway/Caddyfile`), the web app reads it
(`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`) and passes it to the API. Sign-in and enquiry limits and the audit log
depend on this: after changing the proxy, check that a request sent with its own `X-Real-IP` or `X-Forwarded-For` is
still counted against the sender (21 sign-ins a minute with an unknown email must end in 429).

**The bare name `bellmates.org` (since 2027-01-02).** Railway never issued a certificate for it, and Spaceship's own
URL redirect cannot be used (it would discard the CNAME records the other names need). So its A record points at the
Oracle web VM (`84.12.174.142`), whose Caddy holds the certificate and does one thing for that name: forward every
address to `https://www.bellmates.org`. That VM must stay on for the bare name to work; nothing else depends on it.
The Caddyfile on that VM (`/opt/studentsync/Caddyfile`) was changed by hand for this and differs from
`deploy/oracle/Caddyfile`; the file as it was is beside it as `Caddyfile.before-www`. Running `deploy/oracle/deploy.sh web`
would put the old file back and break the forward.

## Free demo environment (Oracle Always Free, PostgreSQL on the API VM)

A zero-cost, publicly reachable environment on two Oracle Always Free micro VMs. Since 2026-11-15 the database is PostgreSQL 18 in a container on the API VM (owner decision; it replaced the Azure SQL free offer, whose auto-pause made the first sign-in after an idle hour take 45–60 s and which paused for the rest of the month once ~55 awake hours were used). It is still a single small server: see the limits below before relying on it.

| Piece | Where | Notes |
|---|---|---|
| Web (Blazor Server) + Caddy | Oracle `VM.Standard.E2.1.Micro` (x64, 1 GB) | Caddy terminates HTTPS for the app and API host names (automatic Let's Encrypt certificates) and proxies the API host to the API VM |
| API + PostgreSQL 18 | second `VM.Standard.E2.1.Micro` | `compose.api.yml`. Port 8080 is open to the VCN only; PostgreSQL listens on the VM's loopback only (SSH tunnel for maintenance). Uploads, Data Protection keys and the database live in Docker volumes on the boot disk |

**One address for the public website.** On the app and admin host names, `/tuition/{LANDING_CODE}` and everything below it redirect permanently to the landing host, so search engines find the site once. `deploy.sh` checks a changed `Caddyfile` in a throwaway Caddy container first and installs it only if it is valid; a refused file is not installed and the deploy stops with the reason. Every deploy then asks Caddy to load the file on disk without dropping connections; if Caddy refuses, the previous file is put back. The same redirect covers `sitemap.xml` and `llms.txt` of those hosts.

**Why two micro VMs.** A tenancy's Always Free ARM allowance may already be used; the AMD micro shape is separate. Memory limits on the API VM: API 600 MB, PostgreSQL 256 MB (`shared_buffers=64MB`, `max_connections=40`), plus 2 GB swap from `cloud-init.yaml`.

**Database logins.** `postgres-init.sh` runs when the data volume is first created: it makes the `studentsync` login (no superuser, no create-role/database) and the `StudentSync` database owned by it. The API uses only that login (`api.env`); the `postgres` superuser (`postgres.env`) is for maintenance and backups.

**Background jobs.** `Jobs__Mode` defaults to `Hangfire` in `compose.api.yml` (reminders, doubt follow-up, exam finalising, recording retention, weekly digest). Set `JOBS_MODE=Inline` in `/opt/studentsync/.env` and re-run `docker compose -f compose.api.yml up -d` to turn the scheduler off if memory gets tight.

**Backups and restore.** `/etc/cron.d/studentsync-backup` runs `/opt/studentsync/backup.sh` nightly at 21:30 UTC: a `pg_dump -Fc` of `StudentSync` (checked with `pg_restore --list`) and a tarball of the `storage` volume, in `/opt/studentsync/backups`: database copies are kept 14 days, file archives the 3 newest (they are the large part and share the disk with the database). If tonight's archive would not leave 3 GB free it is skipped, the log line says `backup PARTIAL` and the script exits 1. When `/opt/studentsync/backup.env` sets `BACKUP_PAR_URL` (a write-only Object Storage pre-authenticated request ending in `/o/`; it expires and must be renewed), both files are also uploaded under the weekday name, giving a rolling 7 days off the VM. The Data Protection keys (`apikeys` volume) are not in the backup; losing them only invalidates outstanding file links. To restore a dump into an empty database:

```bash
docker compose -f compose.api.yml stop api
docker exec -i studentsync-postgres-1 pg_restore -U postgres -d StudentSync --clean --if-exists --no-owner --role=studentsync < backups/studentsync-db-<stamp>.dump
docker compose -f compose.api.yml start api
```

**Weekly restore test.** `/etc/cron.d/studentsync-restore-check` runs `/opt/studentsync/restore-check.sh` on Sundays at
22:30 UTC: it loads the newest dump into a throw-away database `restore_check` in the same container, checks institutes,
users, classes and migrations came back, then drops it (the live database is never touched). The result is in
`/opt/studentsync/restore-check.status` (`ok …` or `FAILED …`) and `/var/log/studentsync-restore-check.log`.

**Default catalogue for an existing institute.** `docker compose -f compose.api.yml run --rm api load-catalogue <institution code>`
adds NCERT / Kerala State / ICSE, Classes 1–12, their subjects and the current academic year — the same idempotent
merge as Academics ▸ "Load default catalogue" (running it again adds nothing).

**Uptime monitoring.** `https://api.84-12-174-142.sslip.io/health/live` (200 when the API runs) and
`/health/ready` (also checks the database) need no sign-in; point a free monitor (e.g. UptimeRobot, every 5 minutes)
at both and at `https://app.84-12-174-142.sslip.io/login`.

**One-click deploy (optional).** `.github/workflows/deploy.yml` deploys from GitHub Actions after CI passes on `main`:
"Run workflow" on the Actions tab, or automatically when the repository variable `AUTO_DEPLOY` is `true`. It needs the
secrets `DEPLOY_SSH_KEY` and `DEPLOY_SSH_CONFIG` (and a `production` environment, where approvals can be required),
backs up the database first, then runs `deploy/oracle/deploy.sh`. Without the secrets it stops before touching anything.

**Payment webhooks.** Online fee payments are recorded when the server confirms them with Razorpay/Stripe: either a
signed webhook to `https://api.84-12-174-142.sslip.io/api/v1/webhooks/payments/{razorpay|stripe}/{institution code}`
(event `payment_link.paid` / `checkout.session.completed`; the URL is shown in Settings ▸ Integrations) or the
15-minute check of open links. Payment links send families to `{App:WebBaseUrl}/payment-done` (default: the first
`Cors__Origins__` entry).

**Institute integrations (Settings ▸ Integrations).** An admin can connect the institute's own SMTP server, an SMS
provider (Twilio or MSG91) and a payment gateway (Razorpay or Stripe). Passwords and secret keys are stored in the
`InstitutionIntegrations` table encrypted with the API's Data Protection keys (`apikeys` volume). Those keys are not in
the nightly backup on purpose (a backup alone cannot reveal the secrets); after restoring onto a new VM, the admin
re-enters the secrets (the page shows them as not saved). Notification email uses the institute's SMTP server when it is
switched on, else `Email__Smtp__*`. Tests call the providers from the API VM, which needs outbound HTTPS and SMTP.

**Limits you accept**

* One VM holds the API, the database and the uploads: if the boot volume is lost, restore from the off-VM backup (up to a day of changes can be lost).
* Web-to-API traffic crosses the private subnet unencrypted. Signed-in sessions live on the `websessions` volume, so restarts and redeploys keep people signed in; deleting that volume or the `webkeys` volume signs everyone out.
* No SMTP. Oracle may reclaim Always Free instances that stay idle for 7 days.

**First-time set-up (summary)**

1. Oracle: a VCN with a public subnet; security list allowing 22, 80 and 443 from anywhere and 8080 from the VCN CIDR only (never 5432); two Ubuntu 24.04 Minimal micro instances launched with `cloud-init.yaml` (swap, Docker, Compose).
2. Host names: any DNS names pointing at the web VM. Without a domain, `app.<ip-with-dashes>.sslip.io` and `api.<ip-with-dashes>.sslip.io` work.
3. On the API VM create `/opt/studentsync/postgres.env` and `api.env`, on the web VM `web.env`, from the `*.example` files (`chmod 600`; the two database passwords must match). Keep generated secrets outside the repository.
4. `deploy/oracle/deploy.sh all` publishes both apps for linux-x64 on your machine, copies the output (plus `postgres-init.sh` and `backup.sh` for the API), builds the runtime image on each VM and starts the services. It needs `~/.studentsync-deploy/ssh_config` with hosts `ss-api` and `ss-web`.
5. Install the backup: `chmod 700 /opt/studentsync/backup.sh` and `echo '30 21 * * * root /opt/studentsync/backup.sh >> /var/log/studentsync-backup.log 2>&1' | sudo tee /etc/cron.d/studentsync-backup`; optionally create `backup.env` with `BACKUP_PAR_URL=…` (`chmod 600`).
6. Start empty with `docker compose -f compose.api.yml run --rm api create-institution …` (see *Release procedure*), or load the fictional demo data once (the seeder only runs in the Development environment, so the one-off container overrides it):

   ```bash
   printf 'ASPNETCORE_ENVIRONMENT=Development\nDemo__Password=<strong password>\nDemo__ForcePasswordChange=true\nEmail__Smtp__Host=\n' > seed.env
   docker compose -f compose.api.yml run --rm --env-from-file seed.env api seed-demo && rm seed.env
   ```

**Updating:** `deploy/oracle/deploy.sh [api|web|all]`. Migrations run when the API starts.

**Moving from the earlier Azure SQL database (done 2026-11-15).** The SQL Server data was copied into a local SQL Server, upgraded there with the last SQL Server migrations, then loaded into PostgreSQL table by table and compared row by row (identical except timestamps, which PostgreSQL stores to the microsecond rather than 100 ns). Password hashes and refresh tokens were copied unchanged, so nobody had to reset a password or sign in again. The SQL Server migrations remain in git history before the `InitialPostgreSql` migration.

**Before real use:** SMTP, durable off-VM file storage and a restore drill — see the checklist above.
