# CredentHR production server

Operations runbook for the box serving <https://credenthr.credentinfotech.com>.

Everything here was read off the running server, not designed on paper. Where a decision looks
odd, the reason it is that way is given — those are usually the parts someone is about to "fix"
back into an outage.

For secrets that must be rotated, see [Deployment.md](Deployment.md).

---

## 1. At a glance

| | |
| --- | --- |
| Host | `200.97.161.150` (`srv1808756`), root SSH |
| Public URL | `https://credenthr.credentinfotech.com` |
| Application | Blazor WebAssembly hosted by ASP.NET Core (`AssetManagement.Server`) |
| Service | `credent-app@credenthr.service` |
| Runs as | `svc-credenthr` (system account, no shell, no home) |
| Listens on | `127.0.0.1:5001` — loopback only, never public |
| Front door | nginx, TLS terminated at the proxy |
| Database | MySQL 8, `credenthr_app` (48 tables) + `credenthr_auth` (11 tables) |
| App root | `/srv/apps/credenthr` |
| Config | `/etc/credent/credenthr.env` |
| Backups | `/var/backups/credent/credenthr`, nightly 02:30 UTC, 30 days |

---

## 2. Technology on the server

| Component | Version | Notes |
| --- | --- | --- |
| Ubuntu | 24.04.4 LTS | x86_64, 15 GB RAM, 4 vCPU, 193 GB disk |
| nginx | 1.24.0 (Ubuntu) | Reverse proxy + TLS. No `http2 on;` directive in this version — see §7 |
| MySQL | 8.0.46 | Bound to `127.0.0.1:3306` only |
| .NET runtime | ASP.NET Core **9.0.18** and 10.0.10 | App targets `net9.0`; both runtimes installed side by side |
| ufw | active | Only OpenSSH and `Nginx Full` are open |
| systemd | — | Process supervision, sandboxing, backup timer |

Nothing is compiled on this box. There is no .NET SDK by design — builds happen on a workstation
or CI, and the server only ever receives a `dotnet publish` output.

---

## 3. Folder structure

```
/srv/apps/credenthr/
├── current -> releases/20260804-110747   symlink; the only thing systemd points at
├── releases/
│   ├── 20260804-110747/                  ← live release (output of `dotnet publish`)
│   └── 20260804-105150/                  ← previous release, kept for instant rollback
└── shared/                               ← SURVIVES EVERY DEPLOY
    ├── keys/                             ← ASP.NET Data Protection keyring
    ├── logs/                             ← Serilog rolling files
    └── uploads/                          ← every user-uploaded file
        ├── AssetsZone/       AttendancePhotos/   CertificatesZone/
        ├── CompaniesZone/    EmployeesZone/      EventPhotos/
        └── LeaveZone/        LettersZone/
```

`current` is a symlink because switching one is atomic. Copying files over a running application
leaves a window where it is half old and half new, and if the copy fails you have neither.
Rollback is `ln -sfn` plus a restart.

`shared/` sits outside `releases/` because a deploy replaces a release directory wholesale.
Anything stored inside it is destroyed. Uploads and the keyring live in a sibling directory the
deploy never touches — that is what makes "deploy" a safe word.

### Writable paths inside the release

The systemd sandbox mounts the entire filesystem read-only except `shared/`. Every directory the
application writes into is therefore a **symlink out of the release into `shared/uploads/`**, created
by the deploy script on every deploy:

```
<release>/wwwroot/EmployeesZone     -> shared/uploads/EmployeesZone
<release>/wwwroot/AssetsZone        -> shared/uploads/AssetsZone
<release>/wwwroot/CompaniesZone     -> shared/uploads/CompaniesZone
<release>/wwwroot/CertificatesZone  -> shared/uploads/CertificatesZone
<release>/wwwroot/LettersZone       -> shared/uploads/LettersZone
<release>/wwwroot/LeaveZone         -> shared/uploads/LeaveZone
<release>/App_Data/AttendancePhotos -> shared/uploads/AttendancePhotos
<release>/App_Data/EventPhotos      -> shared/uploads/EventPhotos
<release>/App_Data/AnnouncementAttachments -> shared/uploads/AnnouncementAttachments
```

Add a new upload directory to the application and you **must** add it to the `link_shared` loop in
`/usr/local/bin/credent-deploy`, or writes to it fail with a read-only filesystem error that reads
like a permissions bug.

### Other locations

```
/etc/credent/credenthr.env              0640 root:svc-credenthr — all configuration
/etc/credent/ports.tsv                  port registry
/etc/systemd/system/credent-app@.service        the service template
/etc/systemd/system/credent-backup.{service,timer}
/etc/nginx/sites-available/credenthr.conf
/etc/nginx/sites-available/00-default-deny.conf
/etc/nginx/snippets/credent-{tls,proxy}.conf
/etc/nginx/conf.d/credent-upgrade-map.conf
/etc/ssl/credent/{fullchain.pem,privkey.pem}
/usr/local/bin/credent-deploy
/usr/local/bin/credent-backup
/var/backups/credent/credenthr/
/var/log/nginx/credenthr.{access,error}.log
```

---

## 4. The systemd service

**Unit name:** `credent-app@credenthr.service`
**File:** `/etc/systemd/system/credent-app@.service` (a template — `%i` expands to `credenthr`)

It is a template because the layout was built to host more than one application. Instantiate a
second one as `credent-app@<name>` and systemd substitutes the name throughout, including the user
account.

Points that matter:

- **`Type=simple`, not `Type=notify`.** The app does not reference
  `Microsoft.Extensions.Hosting.Systemd` and never sends a readiness notification. With
  `Type=notify` systemd waits for a signal that never arrives and marks the start as failed.
- **`ProtectSystem=strict` + `ReadWritePaths=/srv/apps/credenthr/shared`** is the load-bearing pair.
  The process can write to exactly one directory tree and nothing else — it cannot modify its own
  binaries.
- **`After=mysql.service`** so the app does not start before its database is accepting connections.
- **`Restart=always`, capped at 5 failures in 60s**, so a broken release does not restart-loop forever.
- **Resource ceilings:** `MemoryMax=3G`, `CPUQuota=200%`, `TasksMax=512`. Actual usage is ~125 MB.
- Logs go to the journal under `SyslogIdentifier=credent-credenthr`.

---

## 5. Configuration

All configuration is in `/etc/credent/credenthr.env`, mode `0640`, owner `root:svc-credenthr` — the
app can read its secrets and cannot write them.

Format is systemd `EnvironmentFile`: one `KEY=value` per line, **no quotes, no `export`**. A double
underscore maps to configuration nesting, so `ConnectionStrings__MySqlConnection` sets
`ConnectionStrings:MySqlConnection`.

Keys currently set:

```ini
ASPNETCORE_ENVIRONMENT       # Production
ASPNETCORE_URLS              # http://127.0.0.1:5001

# database
UseSqlLite                   # false — MySQL only
MySql__ServerVersion         # 8.0.46, pinned so startup does not probe the server
ConnectionStrings__MySqlConnection
ConnectionStrings__MySqlAuthDbConnection

# paths that must survive a deploy (the release directory is read-only at runtime)
DataProtection__KeyPath              # /srv/apps/credenthr/shared/keys
DataProtection__ApplicationName      # credenthr
Serilog__WriteTo__0__Args__path      # /srv/apps/credenthr/shared/logs/AssetManagement-.log

# public identity
AppBaseUrl
ExternalApi__PublicAssetBaseUrl

# secrets
ExternalApi__Jwt__Key                # startup FAILS without this, deliberately
ExternalApi__DefaultApiKey
AzureAD__ClientSecret
Authentication__Microsoft__ClientSecret
Smtp__Password
```

These beat `appsettings.json`: `Program.cs` re-asserts the environment provider last, so a value set
here always wins over anything checked into the repository.

The deployed `appsettings.json` has its secrets blanked and its SQLite connection strings removed
before packaging. Do not paste real secrets back into it — they belong here.

**After editing this file the service must be restarted** (`systemctl restart`); a reload is not
enough, systemd only reads `EnvironmentFile` at start.

---

## 6. Database

MySQL 8.0.46, listening on `127.0.0.1:3306` only — not reachable from outside the box.

| Schema | Contents |
| --- | --- |
| `credenthr_app` | Application data — 48 tables (`Employee`, `Asset`, `Allocation`, …) |
| `credenthr_auth` | ASP.NET Identity — 11 tables (`AspNetUsers`, roles, permissions) |

The application connects as `credenthr@localhost`, which holds `ALL PRIVILEGES` on those two
schemas and nothing else. It is **not** the MySQL root account; root is not used at runtime.

### Connecting with MySQL Workbench (or any client)

Port 3306 is **not** open to the network and `bind-address` stays `127.0.0.1`. These schemas hold
Aadhaar, PAN and bank details for every employee; putting that behind a single password on a public
port is not a trade worth making. Connect over an SSH tunnel instead — Workbench does this natively
and nothing needs to be exposed.

In Workbench, **Connection Method: Standard TCP/IP over SSH**:

| Field | Value |
| --- | --- |
| SSH Hostname | `200.97.161.150:22` |
| SSH Username | `root` |
| SSH Password / Key | the server's SSH credential |
| MySQL Hostname | `127.0.0.1` |
| MySQL Server Port | `3306` |
| Username | `user` |
| Password | as issued |

The equivalent from a terminal — forward a local port, then point any client at it:

```bash
ssh -N -L 13306:127.0.0.1:3306 root@200.97.161.150
mysql -h 127.0.0.1 -P 13306 -u user -p
```

The `user` account exists **only** as `user@localhost` and `user@127.0.0.1`, with `ALL PRIVILEGES`
limited to `credenthr_app` and `credenthr_auth`. There is deliberately no `user@'%'` — an account
with a `%` host is reachable from anywhere the port is, and is the thing that turns one firewall
mistake into a data breach. MySQL treats `localhost` (unix socket) and `127.0.0.1` (TCP) as separate
accounts, and a tunnel arrives as TCP, which is why both exist.

Note MySQL enforces `validate_password.policy=MEDIUM`: 8+ characters with at least one uppercase,
one lowercase, one digit and one special character.

### Migrations are provider-specific

EF Core generates DDL for whichever provider was active when a migration was scaffolded. The
original set in `AssetManagement.DataContext/Migrations` was scaffolded against **SQLite** — columns
typed `INTEGER`/`TEXT` with `Sqlite:Autoincrement` annotations — and cannot be replayed on MySQL. A
unique index over a `TEXT` column alone fails with:

```
ERROR 1170: BLOB/TEXT column 'NormalizedUserName' used in key specification without a key length
```

The MySQL migrations therefore live in their own assembly,
`AssetManagement.DataContext.MySqlMigrations`, selected via `MigrationsAssembly()` on the `UseMySql`
calls in `Program.cs`. A `DbContext` can carry only one model snapshot per assembly, which is why
this is a separate project and not just another folder.

**Consequence: a schema change needs a migration added to both sets** — the SQLite one for local
development, the MySQL one for production. Scaffold the MySQL side with `DESIGN_MYSQL_CONNECTION`
set, which switches the design-time factories in `AppDbContextFactory.cs` over to MySQL:

```bash
DESIGN_MYSQL_CONNECTION="server=127.0.0.1;port=3306;database=credenthr_app;uid=credenthr;pwd=...;OldGuids=True;AllowZeroDateTime=True;" \
dotnet ef migrations add <Name> \
  --project AssetManagement.DataContext.MySqlMigrations \
  --startup-project AssetManagement/Server \
  --context AppDbContext -o Migrations/App
```

Migrations are applied automatically at startup by `DatabaseProvisioner`, so a release carrying a
new migration applies it on restart. **Take a backup before deploying a release with migrations** —
the automatic rollback restores binaries, not schema.

---

## 7. nginx

Two vhosts are enabled:

| File | Purpose |
| --- | --- |
| `00-default-deny.conf` | Catch-all `default_server`; returns `444` |
| `credenthr.conf` | The application; port 80 redirects to 443 |

**The catch-all is not optional.** With a single vhost, nginx treats it as the default server and
answers for *any* `Host` header — every hostname resolving to this IP, and the bare IP, served the
full application. `444` closes the connection without a response, so only
`credenthr.credentinfotech.com` is answered.

Shared snippets:

- `snippets/credent-tls.conf` — certificate paths, TLS 1.2/1.3, HSTS and security headers.
- `snippets/credent-proxy.conf` — proxy headers. **`X-Forwarded-Proto` is load-bearing**: without it
  the app cannot tell it is being served over TLS, `UseHttpsRedirection` issues a 301 to https,
  nginx forwards the retry over http again, and the browser stops with `ERR_TOO_MANY_REDIRECTS`.
  It also sets the WebSocket upgrade headers that SignalR needs.
- `conf.d/credent-upgrade-map.conf` — defines `$connection_upgrade`, referenced by the proxy
  snippet. Delete it and nginx refuses to start with "unknown variable".

`listen 443 ssl http2;` uses the listen-parameter form deliberately: the standalone `http2 on;`
directive arrived in nginx 1.25.1 and this is 1.24.0.

### TLS

Certificate: `/etc/ssl/credent/fullchain.pem` (cert + intermediate chain), key
`/etc/ssl/credent/privkey.pem` (mode `0600`). Wildcard `*.credentinfotech.com` issued by eMudhra
emSign, **expiring 18 Aug 2026**.

The chain order matters. A missing intermediate works in browsers that have cached it and fails on
Android — which is exactly where the mobile app lives.

```bash
# renewal: replace both files, keep the cert-then-chain order, then
openssl x509 -in /etc/ssl/credent/fullchain.pem -noout -subject -dates
nginx -t && systemctl reload nginx
```

---

## 8. Deploying

Build on a workstation or CI, never on the server:

```bash
dotnet publish AssetManagement/Server/AssetManagement.Server.csproj -c Release -o out
```

**`publish`, not `build`.** A hosted Blazor WASM app resolves its static assets through a manifest
that only `publish` materialises; a `build` output serves a blank white page with no error in
Production.

Before packaging, remove `appsettings.Development.json` and blank the secrets in
`appsettings.json` — the host supplies them. Then:

```bash
tar -C out -czf credenthr.tar.gz .
scp credenthr.tar.gz root@200.97.161.150:/tmp/
ssh root@200.97.161.150 'credent-deploy credenthr /tmp/credenthr.tar.gz'
```

`/usr/local/bin/credent-deploy` unpacks to a timestamped release, validates the payload contains
`AssetManagement.Server.dll`, links the writable paths into `shared/`, swaps the `current` symlink
atomically, restarts the service, then health-checks `http://127.0.0.1:5001/` for 90 seconds. If it
never comes up it **rolls back to the previous release automatically** and prints the last 60 log
lines. Five releases are kept.

---

## 9. Managing the service

```bash
# status and health
systemctl status credent-app@credenthr
systemctl is-active credent-app@credenthr

# start / stop / restart  (restart is required after editing the env file)
systemctl restart credent-app@credenthr
systemctl stop    credent-app@credenthr
systemctl start   credent-app@credenthr

# enable/disable starting at boot
systemctl enable  credent-app@credenthr
systemctl disable credent-app@credenthr

# after editing the unit file itself
systemctl daemon-reload

# logs — live, recent, errors only
journalctl -u credent-app@credenthr -f
journalctl -u credent-app@credenthr -n 100 --no-pager
journalctl -u credent-app@credenthr --since "1 hour ago" -p err

# application's own Serilog files
tail -f /srv/apps/credenthr/shared/logs/AssetManagement-*.log

# nginx
nginx -t && systemctl reload nginx
tail -f /var/log/nginx/credenthr.{access,error}.log

# resource usage per unit
systemd-cgtop
systemctl show credent-app@credenthr -p MemoryCurrent

# confirm nothing is bound publicly — 5001 must show 127.0.0.1 only
ss -tlnp | grep 5001
```

### Rollback

```bash
ls -1t /srv/apps/credenthr/releases/                       # pick the previous timestamp
ln -sfn /srv/apps/credenthr/releases/<timestamp> /srv/apps/credenthr/current.tmp
mv -Tf /srv/apps/credenthr/current.tmp /srv/apps/credenthr/current
systemctl restart credent-app@credenthr
```

This restores binaries only. If the bad release applied a migration, restore the database too.

---

## 10. Backups

`/usr/local/bin/credent-backup`, run by `credent-backup.timer` nightly at **02:30 UTC**, output in
`/var/backups/credent/credenthr/` (mode `700`), retained **30 days**.

Each run writes a gzipped `mysqldump` per schema plus a tar of `shared/uploads`. It reads the
database credentials out of the app's own env file, so it needs no privileged account, and uses
`--single-transaction` so no `LOCK TABLES` grant is required and the app keeps serving during the
dump.

```bash
systemctl start credent-backup            # run one now
systemctl list-timers credent-backup.timer
ls -lh /var/backups/credent/credenthr/
```

### Restore

```bash
# into a scratch schema first — never straight over production
mysql -u root -p -e "CREATE DATABASE restore_test"
zcat /var/backups/credent/credenthr/credenthr_app-<stamp>.sql.gz | mysql -u root -p restore_test
mysql -u root -p -e "SELECT COUNT(*) FROM restore_test.Employee"
```

> These dumps contain the full employee dataset — Aadhaar, PAN and bank details. Keep them `700`,
> and encrypt them if they ever leave this box.

---

## 11. Troubleshooting

| Symptom | Cause |
| --- | --- |
| `ERR_TOO_MANY_REDIRECTS` | `X-Forwarded-Proto` not reaching the app — check `snippets/credent-proxy.conf` is included |
| Blank white page, no error | Artifact built with `build` instead of `publish` |
| Everyone logged out after a deploy | Data Protection keyring not landing in `shared/keys` — check `DataProtection__KeyPath` |
| Read-only filesystem on upload | A writable directory is missing from the `link_shared` loop in `credent-deploy` |
| SSO callback 502, then `AADSTS54005` | nginx header buffer too small for the SSO `Set-Cookie` — see below |
| Service won't start, no log | `Type=notify` in the unit — must be `Type=simple` |
| nginx won't start, "unknown variable" | `conf.d/credent-upgrade-map.conf` deleted |
| Startup hangs on migration | Stale row in `__EFMigrationsLock`; `DatabaseProvisioner` clears locks older than 15 minutes |
| Any hostname serves the app | `00-default-deny.conf` not enabled |

---

### Microsoft SSO

Two things had to be true before SSO worked, and the second one looks like the first one's fault.

**1. The redirect URI must be registered for this hostname.** The app sends
`https://credenthr.credentinfotech.com/signin-microsoft` — the `AddMicrosoftAccount` default
callback path. It must appear under **Authentication → Web → Redirect URIs** in the Azure app
registration (`ab34deba-…`, tenant `cf92019c-…`). Azure validates this *after* the user signs in,
not before, so a missing entry cannot be detected by inspecting the authorize request — the sign-in
page renders normally either way.

**2. nginx needs a larger header buffer.** The handler runs with `SaveTokens = true`, so the access
token is stored in the auth ticket and the encrypted cookie reaches several KB. nginx's default
4k/8k header buffer rejects it:

```
upstream sent too big header while reading response header from upstream   -> 502
```

The browser then retries the callback with a code Azure has already consumed, which surfaces as
`AADSTS54005: authorization code was already redeemed`. **That error is a symptom, not the cause** —
it sends you to Azure when the problem is `proxy_buffer_size` in
`snippets/credent-proxy.conf` (now `32k`). If SSO ever breaks this way again, read the *first*
callback in the access log, not the retries.

Also note `AutoProvision` is `false`: only users who already have an account can sign in with
Microsoft. Everyone else gets "This account isn't set up for Microsoft sign-in" regardless of Azure
being correct. Set `Authentication__Microsoft__AutoProvision=true` to allow self-enrolment.

---

## 12. Known issues

- **The TLS certificate expires 18 Aug 2026.** Renewal is manual — see §7.
- **Secrets in git history.** The Graph client secret, the API key and the old MySQL credentials
  were committed and remain reachable in history. See [Deployment.md](Deployment.md).
- **Deploys run from Azure DevOps** (`azure-pipelines.yml`, manual trigger) or by hand with
  `credent-deploy`. The old `scripts/deploy-remote.sh`, which targeted a `/var/Apps/AssetManagement`
  layout on a different host, has been deleted.
- **`ExternalApi:PublicAssetBaseUrl`** points at `credenthr.credentinfotech.com`. Profile photo URLs
  handed to the mobile app and external APIs resolve directly from `credenthr.credentinfotech.com/EmployeesZone/`.
- **Employee `Gender`, `MaritalStatus` and `EmploymentType`** were unusable in the source SQLite
  data (`MaritalStatus` held the literal string `"MaritalStatus"` in all 167 rows) and did not
  survive the migration to typed MySQL columns. This is pre-existing data quality, not a migration
  defect.
