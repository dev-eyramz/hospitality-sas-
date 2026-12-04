# Hosting setup: Render and Railway

This guide covers the environment and service settings for a live test of the
Dockerized Hospitality SaaS app. The API serves both the staff UI and customer
storefront from the same web service; PostgreSQL is a separate service.

## Before creating services

You will need:

- A Render or Railway account connected to this repository.
- A PostgreSQL database in the same region as the web service.
- A persistent disk/volume, or an S3-compatible object store for uploaded files.
- A domain if you want tenant storefronts on tenant-specific subdomains.
- An SMTP provider if you need account verification, invitations, or password
  recovery emails to work during the live test.

Keep all passwords and tokens in the platform's secret-variable settings. Do not
commit them to this repository.

## Web service environment

Set these variables on the web service:

| Variable | Value / purpose |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `Jwt__SigningKey` | Unique random secret, at least 32 UTF-8 bytes. Generate one with `openssl rand -base64 48`. |
| `Jwt__Issuer` | `hospitality-saas` |
| `Jwt__Audience` | `hospitality-saas` |
| `ConnectionStrings__DefaultConnection` | Npgsql connection string using the database's private host and the `app_user` role. |
| `ConnectionStrings__OutboxWorkerConnection` | Npgsql connection string to the same database using the `app_worker` role. |
| `DataProtection__ApplicationName` | Stable value, e.g. `hospitality-saas`. Keep it the same across deployments. |
| `DataProtection__KeyRingPath` | Persistent-volume path, e.g. `/var/data/data-protection`. |
| `FileStorage__Provider` | `Local` for a single-instance live test with persistent storage; `S3` for object storage. |
| `FileStorage__LocalRootPath` | Required when using `Local`; persistent-volume path, e.g. `/var/data/uploads`. |
| `PORT` | Supplied by Railway/Render; the container uses it automatically and defaults to `8080`. |

Example connection-string shapes (replace every placeholder; do not copy the
angle brackets literally):

```text
ConnectionStrings__DefaultConnection=Host=<private-db-host>;Port=<port>;Database=<database>;Username=app_user;Password=<app-user-password>
ConnectionStrings__OutboxWorkerConnection=Host=<private-db-host>;Port=<port>;Database=<database>;Username=app_worker;Password=<app-worker-password>
```

Use the SSL option recommended by the database provider if it is required.
`app_user` must not have `BYPASSRLS`; `app_worker` is a separate background
worker role. The app does **not** currently read `DATABASE_URL` directly, so
setting only that variable is insufficient.

For Neon, `neon env pull` writes `DATABASE_URL` and
`DATABASE_URL_UNPOOLED` to a local `.env`; use the unpooled URL for migrations.
The API still needs separate `ConnectionStrings__DefaultConnection` and
`ConnectionStrings__OutboxWorkerConnection` values for `app_user` and
`app_worker`, with `SSL Mode=Require`. Pulling Neon variables locally does not
set Railway service variables; add the runtime connection strings to the
Railway app service separately.

### Persistent uploads

For a single-instance test with a mounted volume:

```text
FileStorage__Provider=Local
FileStorage__LocalRootPath=/var/data/uploads
```

Mount the platform volume at `/var/data`, alongside the Data Protection key-ring
path. Local storage is instance-specific; do not scale this configuration to
multiple app instances.

For S3-compatible storage, set:

```text
FileStorage__Provider=S3
FileStorage__S3__Bucket=<bucket>
FileStorage__S3__Region=<region>
FileStorage__S3__AccessKey=<access-key>
FileStorage__S3__SecretKey=<secret-key>
```

`FileStorage__S3__ServiceUrl`, `FileStorage__S3__ForcePathStyle`, and
`FileStorage__S3__PublicBaseUrl` are optional for compatible providers and
public asset URLs. An AWS workload identity can be used instead of static access
keys where available.

## Domain, CORS, and email

For tenant subdomains, set the root domain and CORS apex, for example:

```text
Storefront__BaseDomain=example.com
Cors__StorefrontApexDomains__0=example.com
```

Tenant subdomains require a domain with wildcard DNS and a wildcard domain
routed to the API service. Railway-generated service hostnames are not tenant
wildcard domains.

For testing on a generated Railway hostname, no custom domain or wildcard DNS
is needed. The marketplace opens tenant stores on the same host with an
explicit tenant slug, for example
`https://<service>.up.railway.app/shop/?tenant=<tenant-subdomain>`. Storefront
API requests carry that same tenant slug, which the API resolves against the
tenant records. This avoids cross-origin requests and keeps customer sessions
separate per tenant.

If the marketplace is served from a different origin, allow that exact origin
with `Cors__AllowedOrigins__0`.

Configure wildcard DNS and the corresponding wildcard/custom domain at the
hosting provider. The generated `onrender.com` or `railway.app` hostname is
useful for an initial service check, but is not a substitute for tenant
subdomains. If the management UI is served from a different origin, also set
`Cors__AllowedOrigins__0=https://<management-ui-domain>`.

To send verification and recovery emails, configure SMTP:

```text
Smtp__Host=<smtp-host>
Smtp__Port=587
Smtp__Username=<smtp-username>
Smtp__Password=<smtp-password>
Smtp__FromAddress=<verified-sender-address>
Auth__PasswordResetUrlBase=https://<app-domain>/<reset-page>
Auth__EmailVerificationUrlBase=https://<app-domain>/<verification-page>
```

For a tenant-specific Lettr sender, open **Platform Admin → Integrations**,
choose the tenant, then add an **Email → Lettr** integration with its API key,
verified from address, and optional from name. Tenant email flows use the
active configured provider; Twilio is supported for SMS, not email.

For recovery and verification emails on a generated Railway host, configure
the app's public base URL:

```text
Storefront__SharedBaseUrl=https://<service>.up.railway.app
```

Those email links include the tenant slug and open the correct shared-host
storefront. For tenant-subdomain deployments, use `Storefront__BaseDomain`
instead. Without a working email sender, the app can start, but email-dependent
account flows will not complete normally.

`PlatformAdmin__BootstrapToken` is optional and only needed for initial
platform-admin setup. Use a one-time random value, then remove it after
bootstrap.

Platform-admin browser authentication uses a server-validated opaque session
cookie (`Secure`, `HttpOnly`, and `SameSite=Strict`) rather than a browser-held
JWT. Sessions expire after eight hours and require signing in again.
State-changing platform-admin API requests require a matching CSRF cookie
and header; the same-origin UI manages these automatically. The opaque session
cookie remains visible in browser developer tools, but JavaScript cannot read
it. Do not share cookie values or browser network exports.
For bootstrap requests sent with an API client, first GET
`/api/v1/platform-admin/auth/csrf`, retain its `platform_admin_csrf` cookie, and
send that cookie value in the `X-PlatformAdmin-CSRF` header on the bootstrap
POST. The same CSRF requirement applies to every other platform-admin write.

## Database roles and migrations

The database must have the application roles before the app starts:

- `app_user`: normal request-serving role; no `BYPASSRLS`.
- `app_worker`: background outbox role with the privileges required by the
  worker.
- `app_migrator`: migration role.

For a new database, role creation and schema migrations require a database-owner
connection. The migration runner also requires `APP_USER_PASSWORD`,
`APP_WORKER_PASSWORD`, and `APP_MIGRATOR_PASSWORD`, plus `PGHOST`, `PGPORT`,
`PGDATABASE`, `PGUSER`, and `PGPASSWORD` for the privileged migration
connection. Do not use the owner credentials for the app's normal request
connection.

The migration runner is `db/migrate.sh`. The current runtime Docker image does
not include `psql` or the migration files, so automatic Render/Railway
pre-deploy migrations are **not configured**. Run migrations from a trusted
deployment job/container that has `psql`, the repository's `db/migrations`
directory, and the migration-only credentials. Do not load development seed
data into a live database. Leave `MIGRATION_BASELINE_VERSION` unset for a new
database; only use it for an existing schema after auditing its applied
migrations.

## Render

1. Create a PostgreSQL service and a Docker web service from this repository.
   Keep both in the same region and use the database's internal connection
   details.
2. Set the web-service variables listed above in **Environment**.
3. Add a persistent disk mounted at `/var/data` for a single-instance local
   upload setup, or configure S3-compatible storage.
4. Configure the web service's internal HTTP port to **8080** (or leave the
   platform-provided `PORT` value in place). The container binds to `PORT`,
   defaulting to `8080`.
5. Add your custom domain(s), including wildcard tenant subdomains if needed,
   and configure DNS.
6. Apply migrations separately using the trusted migration job described above.
7. Check `https://<service-domain>/health`; it should return `status: ok` and
   `database: reachable`.

Render references: [Docker deploys](https://render.com/docs/docker),
[Blueprints](https://render.com/docs/blueprint-spec), and
[PostgreSQL connections](https://render.com/docs/postgresql-creating-connecting).

## Railway

1. Create a Railway project, add a PostgreSQL service, and deploy this
   repository as a Docker service using the root `Dockerfile`.
2. Set the web-service variables listed above. Use the PostgreSQL service's
   private host, port, and database name in both connection strings.
3. Attach a persistent volume mounted at `/var/data` for a single-instance
   local upload setup, or configure S3-compatible storage.
4. Configure the service's target port to **8080** (or leave the
   platform-provided `PORT` value in place). The container binds to `PORT`,
   defaulting to `8080`.
5. Generate a Railway domain for an initial check, then configure a custom
   domain and wildcard tenant subdomains if needed.
6. Apply migrations separately using the trusted migration job described above.
7. Check `https://<service-domain>/health`; it should return `status: ok` and
   `database: reachable`.

Railway references: [PostgreSQL](https://docs.railway.com/databases/postgresql),
[Infrastructure as Code](https://docs.railway.com/infrastructure-as-code), and
[public domains](https://docs.railway.com/networking/public-networking).

## Current deployment caveats

- Automated managed-database role provisioning and pre-deploy migrations still
  need a dedicated deployment job/container.
- Use one app instance when storing uploads on a local persistent volume. Use
  object storage before scaling horizontally.
