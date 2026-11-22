# Phase 1 — Security Foundations (MFA/2FA, OAuth/SSO, Rate Limiting)

Delivered as full, working implementations against the existing
HospitalitySaaS codebase — not stubs. Everything follows the
patterns the codebase already established (the `tenant_integration_configs`
pluggable-provider pattern used by email/SMS/payments, the RLS-safe
explicit-transaction pattern in `AuthService.LoginAsync`, the
`IPaymentGatewayFactory`-style per-tenant factory pattern).

## What's in this phase

### 1. MFA / 2FA (pluggable)
- **DB**: `055_mfa_and_oauth.sql` — `user_mfa_credentials`,
  `user_mfa_backup_codes`, `mfa_login_challenges`.
- **Crypto**: `TotpService.cs` — hand-rolled RFC 6238 TOTP (no external
  dependency), Base32 secret generation, `otpauth://` provisioning URI,
  ±1 step clock-drift tolerance, constant-time comparison.
- **Backend**: `MfaService.cs` (enrollment, confirmation, backup codes,
  disable, verification), `AuthService.LoginAsync` now gates on MFA
  (issues a short-lived challenge instead of tokens when enrolled),
  `AuthService.VerifyMfaChallengeAsync` completes the login.
- **API**: `MfaController.cs` — `/api/v1/auth/mfa/{status,policy,
  enroll/totp,enroll/totp/confirm,disable,backup-codes/regenerate,
  verify-login}`.
- **Pluggable policy**: per-tenant MFA requirement (required yes/no,
  which roles, which methods) lives in the *existing*
  `tenant_integration_configs` table (`integration_type='Mfa'`,
  `provider='Policy'`) — configurable through the *existing*
  `PlatformAdminIntegrationsController`, no new admin endpoint needed.
- **UI**: `SecuritySettingsPage.tsx` (enroll/disable/backup codes),
  MFA challenge prompt wired into `LoginPage`.

### 2. OAuth / SSO — Google & Apple (pluggable)
- **DB**: `oauth_accounts`, `oauth_login_states` (PKCE + CSRF state).
- **Backend**:
  - `IOAuthProvider` / `GoogleOAuthProvider` / `AppleOAuthProvider` —
    full authorization-code + PKCE flow, real JWKS-based `id_token`
    signature verification (`OidcIdTokenValidator`), Apple's
    ES256-signed dynamic client-secret JWT.
  - `OAuthProviderFactory` — resolves per-tenant client credentials
    from `tenant_integration_configs` (`integration_type='OAuth'`,
    `provider='Google'|'Apple'`), falling back to platform-wide
    `Oauth:Google` / `Oauth:Apple` in `appsettings.json`.
  - `OAuthLoginService` — authorize-URL issuance, callback handling,
    find-or-create-account, explicit account linking (never implicit
    merge-by-email — see its doc comment on account-takeover risk).
- **API**: `OAuthController.cs` — `/api/v1/auth/oauth/{provider}/
  {authorize-url,callback,link/authorize-url,link/callback}`,
  `/accounts`, `DELETE /accounts/{id}`.
- **UI**: Google/Apple buttons on `LoginPage`, `OAuthCallbackPage`,
  linked-accounts management in `SecuritySettingsPage`.

### 3. Rate limiting middleware (was "not implemented" — now full)
Program.cs's rate limiter now has 5 named policies, all tunable via
`appsettings.json`'s new `RateLimiting` section instead of hardcoded:
- `Global` — per-tenant (or per-IP) baseline across every endpoint.
- `Auth` — tight, per-IP, on register/login/refresh/forgot-password.
- `Mfa` — tighter still, per-IP, on MFA code verification (a 6-digit
  code has a much smaller keyspace than a password).
- `OAuth` — per-IP, on the OAuth authorize/callback endpoints.
- `Sensitive` — per-authenticated-user, opt-in via
  `[EnableRateLimiting("sensitive")]` for future write-heavy or
  abuse-prone endpoints (GDPR export, bulk operations — see Phase 4).

## Configuration
See the new sections in `appsettings.json`:
```json
"Mfa": { "Issuer": "HospitalitySaaS" },
"Oauth": {
  "Google": { "ClientId": "", "ClientSecret": "" },
  "Apple": { "ClientId": "", "AppleTeamId": "", "AppleKeyId": "", "ApplePrivateKeyPem": "" }
},
"RateLimiting": { "Global": {...}, "Auth": {...}, "Mfa": {...}, "OAuth": {...}, "Sensitive": {...} }
```
Per-tenant overrides go through the existing
`PUT /api/v1/platform-admin/tenants/{tenantId}/integrations` endpoint
with `integrationType: "OAuth"` (provider `Google`/`Apple`) or
`integrationType: "Mfa"` (provider `Policy`).

## To run migrations
```
psql -f db/migrations/055_mfa_and_oauth.sql
```
(after `051`–`054`, which should already be applied.)

## Known caveats (same honesty standard as the rest of the codebase)
- Google/Apple OAuth code is written to each provider's documented,
  stable endpoint/claim shapes — not verified against live credentials
  in this environment (no network access to accounts.google.com /
  appleid.apple.com here). Same posture as this codebase's existing
  StripePaymentGateway/TwilioSmsSender caveats.
- Apple's `response_mode=form_post` callback needs a route that
  accepts a POSTed form (not just query params) in a production
  deployment fronted by a server that can relay/rewrite that into the
  SPA's callback route; `OAuthCallbackPage` as shipped reads query
  params, which covers Google's flow and any Apple app configured for
  query-based responses.
- MFA via SMS/Email (as opposed to TOTP) is modeled in the schema/enum
  but not wired to `ISmsSender`/`IEmailSender` yet — only TOTP has a
  working `VerifyUserCodeAsync` path today.

## Next phases (not yet built)
- **Phase 2** — Notifications: push (FCM/APNS, pluggable), in-app
  (DB + existing SignalR hub), email templates (pluggable template
  engine + DB-backed template versioning).
- **Phase 3** — Integrations: accounting export (QuickBooks/Xero,
  pluggable), printer integration (ESC/POS + cloud print, pluggable).
- **Phase 4** — Compliance & platform: GDPR data export/erasure,
  multi-language/i18n (backend + frontend), offline mode
  (service worker + IndexedDB sync queue).
- **Phase 5** — AI/Analytics: auto-scheduling (pluggable, heuristic
  default + external-model hook), demand forecasting (pluggable,
  statistical default + external-model hook).
