# Install

Dokumentsystem runs as a few containers with Docker Compose: the server (web app and API), a worker (thumbnails, text recognition, backups and other background work) and PostgreSQL. Office previews, machine learning, virus scanning and a public links gateway are optional extras.

## What you need

- A 64-bit Linux machine with Docker and Compose v2, on amd64 or arm64. A home server, a NAS that runs Docker, or a VPS all work.
- A local disk for the database. PostgreSQL must not run on an SMB or NFS share; the files themselves can.
- An identity provider that speaks OpenID Connect, such as Authentik, Authelia, Keycloak, Pocket ID or Zitadel. Dokumentsystem has no passwords of its own.
- A reverse proxy with TLS (Caddy, Traefik, Nginx, Nginx Proxy Manager) if people reach it from anywhere but your own machine.

## Steps

1. Make a folder for it and put the two files from the [latest release](https://github.com/elmaxe/dokumentsystem/releases/latest) in it: `docker-compose.yml`, and `env.example` renamed to `.env`. The release's `.env` already names that version. (Taking the files from the `main` branch gives you `edge`, the newest build.)
2. Fill in `.env` (see [Configuration](configuration.md) for every value):
   - `DB_PASSWORD`: a long random value, e.g. from `openssl rand -hex 24`.
   - `PUID` and `PGID`: the user and group that should own the files (`id` shows yours).
   - `ORIGINALS_LOCATION`, `DERIVED_LOCATION`, `BACKUP_LOCATION` and `DB_DATA_LOCATION`: where things are kept. The folders must exist and be writable by `PUID`.
   - `PUBLIC_URL`: the address people use, e.g. `https://docs.example.com`.
   - The `OIDC_*` values, from the next section.
3. Start it: `docker compose up -d`. The first start creates the database; `docker compose ps` shows the server as healthy after a minute or so.
4. Open `PUBLIC_URL` (or `http://<machine>:8080` before the proxy is set up) and sign in. Members of `OIDC_ADMIN_GROUP` get the Admin pages.

## Sign-in

In your identity provider, register a **confidential** OpenID Connect client:

- Redirect URIs: `<PUBLIC_URL>/api/v1/auth/callback`, and `<PUBLIC_URL>/api/v1/auth/app-callback` for the mobile app.
- Post-logout redirect URIs: `<PUBLIC_URL>/api/v1/auth/signed-out` and `<PUBLIC_URL>/api/v1/auth/app-signed-out`.
- Scopes: `openid profile email`, plus `groups` for providers that only send groups when asked (Authelia).

Put its issuer URL, client id and secret in `OIDC_ISSUER`, `OIDC_CLIENT_ID` and `OIDC_CLIENT_SECRET`, and the name to show on the sign-in button in `OIDC_PROVIDER_NAME`. People are created the first time they sign in. To let only some people in, set `OIDC_USER_GROUP`; members of `OIDC_ADMIN_GROUP` (default `dokument-admins`) are admins.

## Reverse proxy

Point the proxy at the server's port (`DOKUMENT_PORT`, default 8080) and keep these in mind:

- **WebSockets** must pass through for `/api/v1/live`, which keeps lists up to date. Caddy and Traefik do this already; in Nginx add the `Upgrade` and `Connection` headers.
- **Uploads** arrive in pieces of up to 32 MiB, so allow request bodies at least that big (`client_max_body_size 64m;` in Nginx). Turn off request buffering if the proxy has it, so big uploads don't fill its disk.
- **`TRUSTED_PROXIES`**: set it to the proxy's address or network, e.g. `172.16.0.0/12` for a proxy in another container. Without it every request seems to come from the proxy, so everyone shares one rate limit and the audit log shows the proxy's address.

A Caddy example:

```
docs.example.com {
	reverse_proxy localhost:8080
}
```

## Optional services

They are Compose profiles. Add the profiles to every `docker compose` command, or list them once in `.env` as `COMPOSE_PROFILES=office,ml`.

| Profile | What it adds | Then |
| --- | --- | --- |
| `office` | Previews of Word, Excel, PowerPoint and OpenDocument files (Gotenberg) | Add `http://gotenberg:3000` under Admin › Settings › Office documents. |
| `ml` | Speech to text for audio and video ([ml/README.md](../../ml/README.md)) | Add `http://ml:3003` under Admin › Settings › Machine learning. It can run on another machine instead. |
| `clamav` | ClamAV, for virus scanning once it is built (not used yet; needs 3–4 GB of RAM) | Nothing yet. |
| `links` | A separate gateway for public links, for a server that is otherwise private (e.g. only over a VPN) | Put the proxy in front of `LINKS_GATEWAY_PORT` and set `LINKS_PUBLIC_URL`. |

## Next

- Look at Admin › Storage: the backup schedule (every day at 03:00 by default) and the file check are on, and **the backups folder should be copied somewhere else**. See [Backup and restore](backup-and-restore.md).
- Admin › System shows at a glance whether backups, file checks and the services are working.
