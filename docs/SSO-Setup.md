# Microsoft Account SSO

The login page offers **Sign in with Microsoft** in addition to email/password. It is powered by
the OAuth `AddMicrosoftAccount` handler and a small provisioning service. The button only appears
when a `ClientId` is configured — with none, the feature is invisible and the password form is
unaffected.

## How it fits together (SOLID split)

| File | Responsibility |
| --- | --- |
| `Server/Auth/ExternalAuthOptions.cs` | Config surface (`Authentication:Microsoft`). Nothing else. |
| `Server/Auth/ExternalLoginPolicy.cs` | Pure decisions: which claim is the email, and domain gating. No dependencies — unit-tested in isolation (`ExternalLoginPolicyTests`). |
| `Server/Auth/IExternalLoginService.cs` | One-method abstraction the controller depends on (`SignInAsync`). |
| `Server/Auth/ExternalLoginService.cs` | Orchestrates the Identity managers: link-existing-or-provision, sign in, block deactivated. Provider-agnostic — it works off `ExternalLoginInfo`, so a second provider (Google, etc.) is a registration change, not a rewrite. |
| `Controllers/Api/AuthorizeController.cs` | Thin: `SsoEnabled`, `MicrosoftLogin` (challenge), `MicrosoftResponse` (callback → service). |
| `Client/Pages/Auth Pages/Login.razor` | Shows the button when `SsoEnabled` reports configured; hits `MicrosoftLogin` with a full-page navigation. |

### Sign-in flow

1. `GET /api/Authorize/MicrosoftLogin` issues an OAuth challenge to Microsoft.
2. Microsoft redirects back to `/signin-microsoft` (the handler's own callback), which lands on
   `GET /api/Authorize/MicrosoftResponse`.
3. `ExternalLoginService.SignInAsync` runs:
   1. **Already linked?** Sign that user straight in (fast path).
   2. **Resolve the email** — `ClaimTypes.Email` → `preferred_username` → `Upn` → `email`
      (Microsoft is inconsistent about which it sends).
   3. **Domain allow-list** — reject if `AllowedEmailDomain` is set and doesn't match.
   4. **Existing app user with that email?** Link the Microsoft login to them and sign in. This is
      what lets an admin-created or M365-synced (passwordless) account sign in via SSO.
   5. **Otherwise** — if `AutoProvision`, create a passwordless account at `DefaultRole`; if not,
      tell them to ask an administrator.
   6. **Deactivated** accounts are refused.
4. Failures bounce to `/login?sso=<reason>`, which the page surfaces as an alert.

## Who may sign in

Signing in with Microsoft is gated **per user**, not by domain. Being in the organisation's Entra
directory is not enough — each account carries an `AllowSsoLogin` flag, toggled by an admin on the
**Users & Access** page (`/user-management`). A member of the same organisation whose account has
SSO login off is refused, even though the OAuth handshake with Microsoft succeeds. The refusal
happens before any sign-in, so they are never briefly authenticated.

- **Allow-list mode** (`AutoProvision: false`, the default) — the user must already exist (added
  manually or via the Microsoft 365 import) and have SSO login switched on.
- **Open mode** (`AutoProvision: true`) — an unknown domain user is auto-created on first sign-in with
  SSO already enabled; the admin can later switch it off.

The `AddSsoLoginFlag` migration turns the flag **on** for every account that already has a linked
Microsoft login, so tightening to allow-list mode does not lock out anyone currently using SSO.

## Azure app registration

In the [Azure Portal](https://portal.azure.com) → **Microsoft Entra ID → App registrations → New
registration**:

1. **Name** — e.g. `Credent Suite – Web SSO`.
2. **Supported account types** — *Single tenant* (only your organisation) is fine and recommended:
   the app signs in against the specific `TenantId`, so it does **not** need to be multi-tenant.
   (If you deliberately choose a multi-tenant type, leave `TenantId` empty to use `/common`, and pair
   it with `AllowedEmailDomain` to restrict who actually gets in.)
3. **Redirect URI** — platform **Web**, value:
   ```
   https://<your-host>/signin-microsoft
   ```
   Add one per environment, e.g.:
   - `https://localhost:5001/signin-microsoft` (local dev — must match the port you run on)
   - `https://your-production-host/signin-microsoft`

   > The path is `/signin-microsoft` — the handler's built-in callback, **not** the
   > `/api/Authorize/...` routes. Getting this wrong is the usual cause of `AADSTS50011`
   > (redirect URI mismatch).
4. After creation, copy the **Application (client) ID** → `ClientId`.
5. **Certificates & secrets → New client secret** → copy the **Value** (not the ID) → `ClientSecret`.
   Note its expiry and set a reminder to roll it.
6. **API permissions** — the defaults (`openid`, `profile`, `email`, `User.Read` under delegated
   Microsoft Graph) are enough; no admin consent required for basic sign-in.

## Configuration keys

Under `Authentication:Microsoft` in `appsettings.json` (or environment / user-secrets):

| Key | Default | Meaning |
| --- | --- | --- |
| `ClientId` | *(→ `AzureAD:ClientId`)* | Application (client) ID. **Empty (and no AzureAD fallback) disables SSO.** |
| `ClientSecret` | *(→ `AzureAD:ClientSecret`)* | Client secret **Value** from Azure. |
| `TenantId` | *(→ `AzureAD:TenantId`)* | Entra tenant to sign in against. Sets the tenant-specific authority (single-tenant apps need this). Empty everywhere = `/common`. |
| `AutoProvision` | `false` | **Allow-list mode (default):** only accounts an admin has added and enabled for SSO may sign in. `true` = open mode: a domain user with no account is auto-created with SSO enabled on first sign-in. |
| `DefaultRole` | `User` | Role assigned to auto-provisioned accounts. Created if missing. |
| `AllowedEmailDomain` | *(empty)* | If set (e.g. `credentinfotec.com`), only emails on that domain may sign in. Empty = any account the app registration permits. |

> **Credential reuse.** `ClientId`, `ClientSecret`, and `TenantId` each fall back to the matching
> `AzureAD:*` key when omitted under `Authentication:Microsoft`. `TenantId` is not set in the
> Microsoft section, so it always comes from `AzureAD:TenantId` — the tenant is configured in one
> place. To sign in with the **same** app registration used for the Graph import, just clear the
> Microsoft `ClientId`/`ClientSecret` and it uses the AzureAD app for both.
>
> The Graph import itself uses `AzureAD:*` for **app-only** access (a daemon reading the directory);
> SSO uses these for a **user** signing in. Same app registration can serve both — it needs a Web
> redirect URI plus delegated `User.Read` for the sign-in half.

## Mobile SSO (partner API)

The web button uses a browser redirect + cookie, which does not fit a native app, and the mobile
API's password login (`POST /api/external/auth/login`) can't authenticate a passwordless SSO user.
So mobile SSO goes through a token bridge:

1. The mobile app runs Microsoft sign-in **itself** (MSAL) against **this same Azure app
   registration** — add a **Mobile/desktop** platform with the MSAL redirect URI, and use the same
   client id. The app requests an **id token** (scope `openid profile email`).
2. It posts that token (with the partner `X-Api-Key`, `login` scope) to:
   ```
   POST /api/external/auth/microsoft
   { "idToken": "<Microsoft id token>" }
   ```
3. The server (`MicrosoftTokenValidator`) validates the token against the tenant — signature via the
   tenant's published keys, issuer `https://login.microsoftonline.com/{TenantId}/v2.0`, audience =
   `ClientId`, not expired — then applies the **same `AllowSsoLogin` gate** as the web flow and, on
   success, returns the identical `{ accessToken, refreshToken, profile }` as password login.

Rejections: `401 invalid_token` (bad/expired token), `403 sso_not_permitted` (account exists but SSO
login is off, or no account in allow-list mode). The id token's audience must equal `ClientId`, so the
mobile app must use this registration's client id (send the **id** token, not a Graph access token).

## Verifying

- `GET /api/Authorize/SsoEnabled` → `{ "microsoft": true }` once a `ClientId` is set; the login page
  reads this to show/hide the button.
- Unit tests: `dotnet test --filter ExternalLoginPolicyTests` covers email-claim fallback and domain
  gating. `AuthorizationMatrixTests` confirms the three SSO endpoints are the intended anonymous ones.
