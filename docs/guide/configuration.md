# Configuration

Settings come from two places:

- **`.env`**, next to `docker-compose.yml`, for what the containers need before they start: addresses, sign-in, folders and the database. Change it, then run `docker compose up -d` to apply.
- **The Admin pages** for everything else, stored in the database: storage quotas, the backup schedule, file checks, exports, trash and version retention, text recognition, video copies, Office previews, machine learning, how long the audit log is kept, and sign-in options. Each section saves on its own, and each change is in the audit log.

## `.env`

### Version and address

| Variable | Default | What it does |
| --- | --- | --- |
| `DOKUMENT_VERSION` | `edge` | The image tag. A release's `env.example` names that release; `edge` is the newest build of `main`. |
| `DOKUMENT_PORT` | `8080` | The port the server listens on, for the reverse proxy. |
| `PUBLIC_URL` | — | The address people use, e.g. `https://docs.example.com`. Sign-in redirects and secure cookies follow it. |
| `TRUSTED_PROXIES` | — | The reverse proxy's address or network, comma-separated, e.g. `172.16.0.0/12`. Needed for real client addresses in rate limits and the audit log. |
| `TZ` | `Etc/UTC` | The containers' time zone, used for the backup schedule until an admin saves it. |

### Sign-in

| Variable | Default | What it does |
| --- | --- | --- |
| `OIDC_ISSUER` | — | The identity provider's issuer URL. Sign-in is off while it is empty. |
| `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` | — | The confidential client registered there ([Install](install.md#sign-in) lists its redirect URIs). |
| `OIDC_PROVIDER_NAME` | — | Shown on the button, "Sign in with …". |
| `OIDC_SCOPE` | `openid profile email` | Add `groups` for providers that need it, such as Authelia. |
| `OIDC_USER_GROUP` | — | Only members of this group may sign in. Empty lets everyone at the provider in. |
| `OIDC_ADMIN_GROUP` | `dokument-admins` | Members are admins. |
| `OIDC_QUOTA_CLAIM` | — | A claim that sets each person's storage at sign-in, such as `50GB`, `1.5TiB`, a byte count or `unlimited`. While set, the Admin pages can't change those people's storage. |
| `OIDC_PICTURE_CLAIM` | `picture` | The claim with each person's profile picture. Set it empty to turn profile pictures off. |

### Folders

| Variable | What it holds |
| --- | --- |
| `ORIGINALS_LOCATION` | Everyone's files and their versions. **The precious part: back it up.** |
| `DERIVED_LOCATION` | Thumbnails, previews and video copies. They are made again when missing, so backing them up is optional. |
| `BACKUP_LOCATION` | The database backups and name lists ([Backup and restore](backup-and-restore.md)). |
| `EXPORT_LOCATION` | Optional: where exports write readable copies of everyone's files. Exports are off while it is empty. Needs room for a full copy. |
| `DB_DATA_LOCATION` | PostgreSQL's files. **Must be on a local disk**, not an SMB or NFS share. |
| `PUID`, `PGID` | The user and group the server and worker run as, so the files get the owner you expect. |

### Database

| Variable | Default | What it does |
| --- | --- | --- |
| `DB_USERNAME` | `dokument` | |
| `DB_DATABASE` | `dokument` | |
| `DB_PASSWORD` | — | Required. A long random value. |

### Public links gateway (profile `links`)

| Variable | Default | What it does |
| --- | --- | --- |
| `LINKS_PUBLIC_URL` | — | The gateway's public address, which owners copy, e.g. `https://links.example.com`. Empty means links use `PUBLIC_URL`. |
| `LINKS_GATEWAY_PORT` | `8090` | The gateway's port, for the proxy in front of it. |
| `LINKS_TRUSTED_PROXIES` | — | That proxy's address or network. |

### Telemetry

`OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_HEADERS` and `METRICS_PORT`: see [Telemetry](telemetry.md). Nothing is sent anywhere while they are empty.

## More settings for the containers

These aren't in `.env.example`, but can be added to the server's or worker's `environment:` in `docker-compose.yml`:

| Variable | Default | What it does |
| --- | --- | --- |
| `GOTENBERG_URL` | — | Gotenberg's address. Wins over the Admin setting, which then can't be changed. |
| `Worker__ThumbnailConcurrency`, `Worker__MetadataConcurrency` | `2` | How many thumbnails or file details the worker makes at once. |
| `Worker__TextConcurrency`, `Worker__TranscodeConcurrency` | `1` | The same for text recognition and video copies. |
| `Worker__OcrLanguages` | `swe+eng` | The languages Tesseract reads in scans. |
| `OIDC_GROUPS_CLAIM` | `groups` | The claim that lists a person's groups. |
