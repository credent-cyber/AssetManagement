# CredentHR — deployment runbook

Everything needed to run, deploy, and recover the HR portal on the Credent VPS.
Written for whoever holds the pager next.

Compiled from the running host on **08 September 2026**, verified against release
`20260908-063416`. Where this document and the server disagree, the server is right.

Siblings, and what each is for: [Deployment.md](Deployment.md) covers the environment
variables the app needs and **the secrets and employee data still reachable in git history**
— read that one before handing this repository to anyone. [Server-Setup.md](Server-Setup.md)
covers building the host from scratch; [CICD-Setup.md](CICD-Setup.md) the Azure pipeline.
This file is the operational reference for a host that already exists.

> **Secret values are deliberately excluded.** They live only in
> `/etc/credent/credenthr.env` on the host (root-readable) and in your password manager.
> Do not paste them into tickets, chat, or a copy of this file.

| | |
|---|---|
| Public URL | `credenthr.credentinfotech.com` |
| Host | `200.97.161.150` |
| systemd unit | `credent-app@credenthr` |
| Loopback port | `127.0.0.1:5001` |
| App root | `/srv/apps/credenthr` |
| Runs as | `svc-credenthr` |
| Databases | `credenthr_app`, `credenthr_auth` |

---

## 1. The stack

A hosted Blazor WebAssembly app: ASP.NET Core on .NET 9 serves both the API and the client
bundle. Kestrel listens on loopback only; nginx terminates TLS and proxies to it.

Two apps share this box — `credenthr` and `boms` — under one templated systemd unit and one
deploy script, so anything below naming `%i` applies to both.

```
DNS  ->  nginx :443  ->  Kestrel 127.0.0.1:5001  ->  dotnet (svc-credenthr)  ->  MySQL :3306
         TLS, gzip,
         25 MB cap
```

| | |
|---|---|
| Operating system | Ubuntu 24.04.4 LTS, kernel 6.8.0-134 |
| Runtime | `Microsoft.AspNetCore.App 9.0.18` (10.0.11 also installed; the app targets `net9.0`) |
| Web server | nginx/1.24.0 — no `http2 on;` directive at this version, hence the listen-parameter form |
| Database | MySQL 8.0.46 |
| Entry assembly | `AssetManagement.Server.dll` |
| Port registry | `/etc/credent/ports.tsv` — app / port / hostname; the deploy script reads the port from here |

---

## 2. Files on disk

Releases are immutable and timestamped; `current` is a symlink swapped atomically. Anything
the app writes lives in `shared/`, which survives deploys — the release directory itself is
read-only at runtime, enforced by the systemd sandbox.

```
/srv/apps/credenthr/
├── current -> releases/20260908-063416   # atomic symlink
├── releases/                             # last 5 kept, older pruned on success
│   ├── 20260907-162204/
│   ├── 20260907-174402/
│   └── 20260908-063416/
└── shared/                               # the only writable path (411 MB)
    ├── keys/                             # Data Protection ring — see warning
    ├── logs/                             # Serilog, one file per day
    └── uploads/
        ├── EmployeesZone/                # Aadhaar, PAN, passbooks, photos
        ├── CertificatesZone/  LettersZone/  LeaveZone/
        ├── SupportZone/                  # support ticket attachments
        ├── AssetsZone/  CompaniesZone/
        └── AttendancePhotos/  EventPhotos/  AnnouncementAttachments/
```

On deploy the script replaces each upload directory inside the release with a symlink into
`shared/uploads/`, seeding from the artifact only if the shared copy is empty. That is why
uploaded files survive a release, and why a release directory must never be edited by hand.

> **Do not delete `shared/keys/`.** It holds the ASP.NET Data Protection key ring. Losing it
> invalidates every auth cookie and anything else encrypted at rest — every user is signed
> out and any protected payload becomes unreadable.

---

## 3. The service

One templated unit serves both apps. The instance name is the app name, so this one is
`credent-app@credenthr` — there is no unit called `credenthr`, which is the usual first
stumble.

```bash
systemctl status credent-app@credenthr
systemctl restart credent-app@credenthr
journalctl -u credent-app@credenthr -f
```

| | |
|---|---|
| Unit file | `/etc/systemd/system/credent-app@.service` |
| Runs as | `svc-credenthr` — uid 108, `/usr/sbin/nologin`, no home |
| Working dir | `/srv/apps/credenthr/current` |
| Restart policy | Always, 5 s delay; 5 attempts per 60 s before systemd gives up |
| Resource caps | MemoryMax 3G, CPUQuota 200%, TasksMax 512 |
| Journal identity | `credent-credenthr` |

### Sandbox

The unit runs under `ProtectSystem=strict` with a single
`ReadWritePaths=/srv/apps/credenthr/shared`. The entire filesystem — including the app's own
binaries — is read-only to the process; a path traversal or errant write cannot reach the
other app's data or modify the release. Also set: `NoNewPrivileges`, `PrivateTmp`,
`PrivateDevices`, `ProtectHome`, `ProtectKernelTunables`, `ProtectKernelModules`,
`ProtectControlGroups`, `RestrictSUIDSGID`, `LockPersonality`, and address families limited
to `AF_INET AF_INET6 AF_UNIX`.

If a future feature needs to write somewhere new, it fails with a permission error that
looks nothing like one. Add the path to `ReadWritePaths` under `shared/` rather than
relaxing the sandbox.

---

## 4. Configuration

Runtime configuration comes from `/etc/credent/credenthr.env`, loaded by systemd as an
`EnvironmentFile`. Double underscores map to configuration nesting, and these values beat
anything in the shipped `appsettings.json` — which is sanitised at publish time and ships
with its secret fields blank. The host file is the only place real values exist.

| Key | Purpose |
|---|---|
| `ASPNETCORE_ENVIRONMENT`, `ASPNETCORE_URLS` | Environment name and the loopback bind address |
| `ConnectionStrings__MySqlConnection`, `ConnectionStrings__MySqlAuthDbConnection` | The two schemas. Both carry `OldGuids=True` — **required**, see §5 |
| `DataProtection__KeyPath`, `DataProtection__ApplicationName` | Points at `shared/keys` so the ring outlives a release |
| `Serilog__WriteTo__0__Args__path` | Points at `shared/logs`, same reason |
| `AppBaseUrl`, `ExternalApi__PublicAssetBaseUrl` | Public identity used in generated links and mobile asset URLs |
| `ExternalApi__Jwt__Key`, `ExternalApi__DefaultApiKey`, `AzureAD__ClientSecret`, `Authentication__Microsoft__ClientSecret`, `Smtp__Password` | Secrets. **Startup fails deliberately if `ExternalApi__Jwt__Key` is absent** rather than falling back to a default |

Editing that file requires `systemctl restart credent-app@credenthr` to take effect.

---

## 5. Database

MySQL runs on the same host, reachable on loopback. The app holds its own account with
rights on its two schemas and nothing else — it is not a root client.

| | |
|---|---|
| Schemas | `credenthr_app` (business data), `credenthr_auth` (Identity: users, roles, permission grants) |
| Account | `credenthr@localhost` — `ALL PRIVILEGES` on those two schemas, `USAGE` elsewhere |
| Migrations | Applied automatically at startup by `DatabaseProvisioner`. No manual step on deploy. |
| Current head | `20260908061720_AddSupportTickets` |

### Two things that will bite

**`OldGuids=True` must stay in the connection string.** With it, Pomelo maps `Guid` to
`binary(16)`; without it, `char(36)`. Every `ConcurrencyToken` column in production is
`binary(16)`. Drop the flag and EF will silently propose converting all of them — a rewrite
of live concurrency tokens across ten tables. The same applies when scaffolding migrations:
the design-time factory forces the flag on for exactly this reason. **If a generated
migration contains `AlterColumn` operations you did not ask for, stop and check the flag
before applying it.**

**Migrations are provider-specific.** Two sets exist — SQLite in
`AssetManagement.DataContext` and MySQL in `AssetManagement.DataContext.MySqlMigrations`.
Adding an entity requires scaffolding *both*; a MySQL-only omission is invisible in local
development and fails in production the moment the table is touched.

---

## 6. Deploying

Two halves: build the artifact on a workstation, then hand it to `credent-deploy` on the
server. The script does the release swap, the health check, and the rollback — do not swap
the symlink by hand.

### On the workstation

```bash
dotnet publish AssetManagement/Server/AssetManagement.Server.csproj -c Release -o ./pub

# Blank the secret fields before they can leave the machine.
node scripts/sanitize-appsettings.js ./pub/appsettings.json

# Then verify nothing survived. Treat any hit as a stop.
grep -i "password\|clientsecret\|defaultapikey" ./pub/appsettings.json

tar -czf app.tar.gz -C ./pub .
```

The archive is ~105 MB. Plain `scp` has repeatedly dropped it mid-transfer on this link —
split into 10 MB parts, verify each part's md5 on the far side, retry only the parts that
fail, then reassemble and check the whole archive's md5 before deploying.

### On the server

```bash
credent-deploy credenthr /tmp/credenthr-upload/app.tar.gz
```

What it does, in order:

1. Unpacks into `releases/<UTC timestamp>/`, refusing the payload if
   `AssetManagement.Server.dll` is absent.
2. Deletes any `appsettings.Development.json` — repository config must never beat host config.
3. Replaces the upload directories with symlinks into `shared/uploads/`.
4. Chowns the release to `svc-credenthr` and swaps `current` with `mv -T`, atomic over a symlink.
5. Restarts the unit, then polls `http://127.0.0.1:5001/` every 2 s for up to **90 seconds**.
6. On success, prunes to the **5** most recent releases. On failure, rolls back automatically.

> **Migrations run at startup, inside that 90-second window.** Take a database dump before
> any deploy carrying a schema change, and expect a longer first request while it applies.

---

## 7. Rollback

Automatic on a failed health check: the script repoints `current` at the previous release,
restarts, prints the last 60 journal lines, and exits non-zero. Nothing to do.

To roll back later — after a deploy that passed its health check but is misbehaving —
repoint the symlink yourself. The previous four releases are still on disk.

```bash
ls -1t /srv/apps/credenthr/releases/          # pick the one to return to

ln -sfn /srv/apps/credenthr/releases/20260907-174402 /srv/apps/credenthr/current.tmp
mv -Tf /srv/apps/credenthr/current.tmp /srv/apps/credenthr/current
systemctl restart credent-app@credenthr
```

> **A code rollback does not undo a migration.** Schema changes are applied forward at
> startup and are not reversed by repointing the symlink. If the bad release migrated the
> database, restore the pre-deploy dump as well — otherwise old code meets a newer schema.

---

## 8. Logs and health

| | |
|---|---|
| Application (journal) | `journalctl -u credent-app@credenthr -f` |
| Application (Serilog) | `/srv/apps/credenthr/shared/logs/AssetManagement-YYYYMMDD.log` |
| nginx access | `/var/log/nginx/credenthr.access.log` |
| nginx error | `/var/log/nginx/credenthr.error.log` |
| Health probe | `curl -fsS http://127.0.0.1:5001/` — what the deploy script uses |

```bash
journalctl -u credent-app@credenthr -p err --since "1 hour ago"   # errors only
ss -ltnp | grep 5001                                              # is it listening?
```

---

## 9. Backups

`credent-backup.timer` fires **daily at 02:30 UTC** (persistent, so a missed run catches up
on boot). For every app in the port registry it dumps both schemas and tars the uploads
tree, reading credentials from that app's own env file rather than a privileged account.

| | |
|---|---|
| Destination | `/var/backups/credent/credenthr/` — mode 700, root only |
| Contents | `credenthr_app-<stamp>.sql.gz`, `credenthr_auth-<stamp>.sql.gz`, `uploads-<stamp>.tar.gz` |
| Retention | 30 days |
| Run by hand | `systemctl start credent-backup` |
| Currently on disk | **28 GB** of 193 GB (154 GB free) — the uploads tarball alone is ~390 MB per run |

### Restore

```bash
systemctl stop credent-app@credenthr
zcat /var/backups/credent/credenthr/credenthr_app-<stamp>.sql.gz | mysql -u root -p credenthr_app
systemctl start credent-app@credenthr
```

> **These backups sit on the same disk as the data they protect.** They cover a bad
> migration or a mistaken delete; they do not cover losing the VPS. Copying them off-box is
> the single most valuable thing to add — and the dumps contain Aadhaar, PAN and bank
> details, so encrypt them before they leave the host.

---

## 10. TLS and network

| | |
|---|---|
| Site config | `/etc/nginx/sites-enabled/credenthr.conf` |
| Certificate | Let's Encrypt, ECDSA — expires **16 Nov 2026**, renewed by `certbot.timer` twice daily |
| Cert path | `/etc/letsencrypt/live/credenthr.credentinfotech.com/` |
| Upload limit | `client_max_body_size 25m` — raise here *and* in the app if attachments grow |
| Compression | gzip on for wasm, js, css, json — a Blazor first load is large without it |
| Unmatched hosts | `00-default-deny.conf` returns **444** (connection closed, no response) |
| Firewall (ufw) | OpenSSH, Nginx Full, and 3306/tcp from `172.28.0.0/16` only (container → host MySQL) |

MySQL is not exposed publicly: Kestrel binds loopback, and the only 3306 rule is scoped to a
private container subnet. Port 80 redirects to 443 unconditionally.

```bash
nginx -t && systemctl reload nginx     # always test before reloading
certbot renew --dry-run                # check renewal is healthy
```

### Private file zones

Uploads live under `wwwroot`, which the static file middleware would otherwise serve to
anyone. `PrivateZoneGuard` runs ahead of it and requires an authenticated session plus a
permission per zone:

| Zone | Requires |
|---|---|
| `EmployeesZone` | `employee.view` — except `ProfilePhoto`, which needs only an account |
| `LettersZone` | `letter.view` |
| `CertificatesZone` | `certificate.generate` |
| `LeaveZone` | `leave.view` |
| `Private` | `letter.manage` |
| `SupportZone` | any signed-in user |
| `AssetsZone`, `CompaniesZone` | public by design — asset images and the logos on the sign-in page |

> **A new upload directory is not protected until it is added to that guard.** If you add a
> zone, add it there in the same change, then confirm an anonymous request returns 401.

---

## 11. Handover gaps

Known and open as of 08 September 2026. Listed so the receiving team inherits the real
picture rather than discovering it.

| Severity | Item |
|---|---|
| **Blocker** | **Only one SSH key can reach the server.** `/root/.ssh/authorized_keys` holds a single entry, `claude-deploy@credent`. Nobody else can deploy or administer the host until their public keys are added. Do this first. |
| **Risk** | **Backups are on the same disk as the data.** No off-box copy exists. See §9. |
| Watch | **Deploys run as `root`.** `credent-deploy` needs to chown into the service account, but a scoped sudo rule would be safer than a root login per release. |
| Watch | **No logrotate for the application's own logs.** Only nginx has a rule; Serilog writes one file per day into `shared/logs` and nothing prunes them. Small today, unbounded over time. |
| Watch | **Backup volume.** 28 GB and growing — a ~390 MB uploads tarball every night for 30 days. Fine against 154 GB free; worth a look before it isn't. |
| Note | **.NET 10.0.11 is installed alongside 9.0.18.** The app targets `net9.0` and rolls forward within the 9.x band. Removing the 9 runtime would break it. |
| Note | **No staging environment.** Releases go straight to production behind the health check and automatic rollback. That catches a process that will not start — not a bad migration or a logic regression. |
