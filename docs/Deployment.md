# Deployment

## Required environment variables

The application refuses to start without `ExternalApi__Jwt__Key`. That is deliberate: the external
JWT is the only thing binding a token to a user, and the value that used to sit in `appsettings.json`
was the literal placeholder `CHANGE_ME_…`. Anyone reading the repository could mint a token for any
employee, including an administrator. A missing key now stops the process rather than quietly
falling back to something published.

Supply these through the environment — systemd `EnvironmentFile`, container secrets, whatever the
host offers. Never in `appsettings.json`; the double underscore maps to configuration nesting.

| Variable | Purpose |
| --- | --- |
| `ExternalApi__Jwt__Key` | Signing key for mobile/partner tokens. 32+ chars, random. **Startup fails without it.** |
| `ExternalApi__DefaultApiKey` | The key the mobile app presents as `X-Api-Key`. Omit and no key is seeded. |
| `AzureAd__ClientSecret` | Microsoft Graph app-only credential (SharePoint, mail, Teams activity feed). |
| `Authentication__Microsoft__ClientSecret` | Web SSO, if enabled. |
| `Smtp__Password` | Outbound mail, if enabled. |

Generate the two secrets with real entropy:

```bash
openssl rand -base64 48
```

### Why the ordering matters

`Program.cs` used to re-add `appsettings.json` *after* the environment provider. In .NET the last
provider wins, so environment variables were silently overridden by the committed file — setting
`ExternalApi__Jwt__Key` on a host had no effect whatsoever. The environment provider is now
re-asserted last, so a secret supplied by the deployment always beats anything checked in.

## What must be rotated before this goes anywhere public

These were committed to git and are in history. Removing them from the working tree does not
un-disclose them; history is still there for anyone who has cloned.

- The Microsoft Graph client secret that was in `appsettings.json` and `appsettings.Development.json`
- The API key that was a `const` in `ApiKeySeeder.cs` — it also shipped inside the mobile bundle
- Any password that appeared in `appsettings*.json`
- The Identity account passwords in the committed `AssetAUTH-db.db`

### The employee data is a separate problem

`AssetManagement/Server/Data/` held live SQLite databases across dozens of commits: **167 employees**
with Aadhaar numbers, PAN numbers, bank account numbers and IFSC codes, dates of birth, mobile
numbers and home addresses. They are untracked now and `Data/*` is ignored, but every one of those
blobs remains reachable in history.

Aadhaar, PAN and bank account numbers cannot be rotated. Deciding what follows from that — who has
cloned the repository, whether this is reportable under the DPDP Act — is not a technical question
and is not answered by this file.

Purging history (`git filter-repo`, or a fresh repository) rewrites every commit hash and needs
coordination with everyone holding a clone.

## Deploying

Deployment is `azure-pipelines.yml` (manual trigger) driving `/usr/local/bin/credent-deploy` on the
server — see [CICD-Setup.md](CICD-Setup.md) and [Server-Setup.md](Server-Setup.md). Production state
lives in `/srv/apps/credenthr/shared/`, a sibling of the release directory that a deploy never
touches, so a release can never overwrite the database or the uploads. Secrets are blanked out of
the published `appsettings.json` by `scripts/sanitize-appsettings.js` and supplied at runtime from
`/etc/credent/credenthr.env`.

The database is created and migrated on first run. The `Data` directory is kept in the repository by
a `.gitkeep`; its contents never are.

For the running host itself — the systemd unit and its sandbox, the release layout, rollback,
backups, TLS and the private file zones — see [Runbook.md](Runbook.md).
