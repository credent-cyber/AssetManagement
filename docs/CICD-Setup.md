# CI/CD — CredentHR (Azure DevOps Pipelines)

[`azure-pipelines.yml`](../azure-pipelines.yml) builds the hosted Blazor WASM + ASP.NET Core app,
runs the tests, and deploys it to the production server over SSH.

**It is manual only.** Nothing deploys on a push or a pull request. Run it from
**Pipelines → CredentHR → Run pipeline**, choose the branch, press **Run**.

That is deliberate. A deploy restarts the service, and startup runs
`DatabaseProvisioner → Database.Migrate()`. A release carrying a migration changes the production
schema the moment it starts, so the decision of *when* belongs to a person.

For what the server itself looks like, see [Server-Setup.md](Server-Setup.md).

---

## Target

| Piece | Value |
| --- | --- |
| Host | `200.97.161.150` |
| Public URL | `https://credenthr.credentinfotech.com` |
| Front door | nginx `:443` → Kestrel `http://127.0.0.1:5001` |
| Service | `credent-app@credenthr.service`, runs as `svc-credenthr` |
| App root | `/srv/apps/credenthr` — `releases/`, `current` symlink, `shared/` |
| Deploy tool | `/usr/local/bin/credent-deploy` |
| Database | MySQL 8, `credenthr_app` + `credenthr_auth` |

> The old server (`203.161.58.201`, Apache, `/var/Apps/AssetManagement`, SQLite,
> `assetmanagement.service`) is no longer a deployment target and no longer appears in this
> pipeline. `scripts/deploy-remote.sh`, which drove it, has been removed.

---

## One-time setup

### 1. Create the SSH service connection

**Project Settings → Service connections → New service connection → SSH.**

| Field | Value |
| --- | --- |
| Connection name | `credenthr-prod-ssh` — must match `sshServiceConnection` in the YAML |
| Host name | `200.97.161.150` |
| Port | `22` |
| User name | `root` |
| Private key | paste the **private** half of a deploy key |

Use a key, not the root password. Generate a dedicated pair, put the **public** half in the
server's `~/.ssh/authorized_keys`, and paste the **private** half here:

```bash
ssh-keygen -t ed25519 -f ./credenthr-deploy -N "" -C "azure-devops@credenthr"
ssh-copy-id -i ./credenthr-deploy.pub root@200.97.161.150
```

The key exists only in the service connection. It is never in this repository, never in a pipeline
variable, and never printed in a log.

### 2. Create the environment (this is what gives you an approval gate)

**Pipelines → Environments → New environment → `credenthr-production`** (None as the resource).

Then **⋮ → Approvals and checks → Approvals**, and add whoever should sign off. The deploy stage
targets this environment, so the build runs, the tests run, and then the pipeline waits for a human
before anything touches production. Skip this and the deploy proceeds straight after the build.

### 3. Create the pipeline

**Pipelines → New pipeline → Azure Repos Git →** this repo **→ Existing Azure Pipelines YAML file →**
`/azure-pipelines.yml` → **Save** (not "Save and run").

---

## Running it

**Pipelines → CredentHR → Run pipeline.** Two checkboxes:

| Parameter | Default | When to change it |
| --- | --- | --- |
| Run the test suite | on | Leave it on. Off only for a hotfix where you have already run the tests. |
| Deploy after a successful build | on | Turn off to build and package without deploying — useful to confirm a branch compiles. |

---

## What a run does

**Build stage** — installs the .NET 9 SDK, strips the committed `wwwroot/*Zone` upload folders
(their filenames contain `%40`, spaces and commas, which break the static-web-assets build on
Linux; the server keeps its own copies in `shared/uploads`, which no deploy touches), restores,
runs the tests, publishes, sanitises, packages, and uploads the artifact.

Two steps there are load-bearing:

- **`publish`, not `build`.** A hosted Blazor WASM app resolves its static assets through a
  manifest only `publish` materialises. A `build` output serves a blank white page with no error.
- **Sanitise and verify.** `scripts/sanitize-appsettings.js` blanks every credential and removes
  the SQLite connection strings, then the pipeline greps the result and **fails the build** if any
  secret-shaped key still holds a value. Production reads its secrets from
  `/etc/credent/credenthr.env`, and `Program.cs` re-asserts the environment provider last so those
  always win.

**Deploy stage** — waits for approval if you configured one, then:

1. **Backs up the database** (`systemctl start credent-backup`) before anything else. `credent-deploy`
   rolls back binaries, not schema, so the backup is what covers a bad migration. It runs on every
   deploy, not just ones with migrations.
2. Uploads the tarball to `/tmp`.
3. Runs `credent-deploy`, which unpacks to a timestamped release, links the writable paths into
   `shared/`, swaps the `current` symlink atomically, restarts the service, and polls the health
   endpoint — rolling back to the previous release and failing the step if it never comes up.
4. Verifies the release, the service state and a local `HTTP 200`, and prints any error-level log
   lines from the last two minutes.
5. Verifies the public URL from outside, so the check covers nginx and TLS, not just Kestrel.

---

## Things that will bite

**A schema change needs a migration in *both* assemblies.** SQLite for local development, MySQL for
production — see [Server-Setup.md](Server-Setup.md) §6. A change with only the SQLite migration
looks fine locally and does nothing in production, because the MySQL set is what runs there.

**Editing an already-applied migration does nothing.** EF records what it has applied and never
replays it. Data fixes need a new migration, or a one-off statement run against the database.

**A new upload directory needs a `link_shared` entry** in `/usr/local/bin/credent-deploy`. The
systemd sandbox mounts the release read-only, so a directory the app writes to that is not
symlinked into `shared/` fails with a read-only filesystem error that reads like a permissions bug —
and gets wiped by the next deploy.

**`AuthorizationMatrixTests` fails the build on purpose** when an endpoint becomes reachable without
a login and has not been reviewed, or when the reviewed list names an endpoint that is no longer
anonymous. Both directions are failures: the list is only worth having if it is kept honest. Fix the
endpoint or update the list with the reason — do not delete the test.

---

## Rollback

The pipeline rolls back automatically when a release fails its health check. To go back after a
deploy that came up healthy but is wrong:

```bash
ssh root@200.97.161.150
ls -1t /srv/apps/credenthr/releases/          # five are kept
ln -sfn /srv/apps/credenthr/releases/<timestamp> /srv/apps/credenthr/current.tmp
mv -Tf /srv/apps/credenthr/current.tmp /srv/apps/credenthr/current
systemctl restart credent-app@credenthr
```

That restores binaries only. If the bad release applied a migration, restore the database from
`/var/backups/credent/credenthr/` as well — the backup the deploy took immediately beforehand.
