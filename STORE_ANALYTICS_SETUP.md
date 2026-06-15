# Store Analytics (TASK-46) — Azure AD App Registration Spec

The `store_report` tool is built and wired; it just needs credentials. This is the
**exact spec** to register — decided by the code, not guessed. Do the registration in
one session and paste the secret straight into the ready tool (the secret value is shown
only once, and secrets expire).

## What the code does (so the spec is unambiguous)
- **Auth flow:** app-only **client credentials** — no user sign-in.
  - ⇒ **No MFA** involved (app+user flows now require MFA as of Apr 2026; app-only avoids it).
  - ⇒ **No redirect URI** needed.
- **Token:** `POST https://login.microsoftonline.com/{tenant}/oauth2/token`
  with `grant_type=client_credentials`, `resource=https://manage.devcenter.microsoft.com`.
- **Data:** `GET https://manage.devcenter.microsoft.com/v1.0/my/analytics/{appacquisitions|ratings|reviews}`.

## The registration spec
| Item | Value |
|---|---|
| Directory | **Single-tenant** (your Partner Center's Azure AD tenant) |
| App type | **Confidential client (Web)** — Azure AD / Entra app registration |
| Redirect URI | **None** (client-credentials flow doesn't use one) |
| Azure AD **API permissions** | **None** — the Store API is NOT authorized via Graph/API permissions |
| How access is granted | **Partner Center → Account settings → User management → Azure AD applications** — add this app and assign a role that includes **Analytics** (Manager works) |
| Client secret | Certificates & secrets → **New client secret** → copy the **Value** (not the Secret ID). Note its **expiry**. |

> Key point: this links via the **Partner Center Users page**, not pure Azure AD
> permissions. Registering the app in Azure AD alone does nothing until it's added under
> Partner Center User management with an analytics-capable role.

## What to capture (3 secrets + 1 per app)
1. **Directory (tenant) ID** — Azure AD app Overview, "Directory (tenant) ID".
2. **Application (client) ID** — same Overview page.
3. **Client secret VALUE** — from Certificates & secrets (shown once).
4. **Store ID** for each app (12-char product ID, e.g. `9NBLGGH4R315`) — Partner Center →
   the app → **Product identity** → "Store ID". (CAT now; FocusLens later.)

## Load it into the ready code (S1-2)
```
dotnet run --project Aegis.Console -- --store-config
```
Paste tenant ID, client ID, secret (hidden), then `app name → Store ID` pairs
(e.g. `cat` → `9NBLGGH...`). Stored DPAPI-encrypted in SecretStore, like every other key.

## Verify (S1-3)
```
dotnet run --project Aegis.Console -- --test-store cat week raw
```
The `raw` flag dumps the live JSON from each endpoint — that confirms the real field
shapes for ratings/reviews so any parser field-name tweaks can be made against reality
(acquisitions math is already unit-tested). Then "how's CAT doing this week" in the app
should match the Partner Center dashboard.

## Menu-path caveat
Azure portal and Partner Center menus move constantly. The **spec above is authoritative**
(what to create); the exact click-path is walked live in S1-2 against the current UI.
