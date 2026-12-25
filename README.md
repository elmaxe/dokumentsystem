# Dokumentsystem

A self-hosted, free and open-source alternative to Google Drive, in the spirit of Immich: your files, scans, photos and recordings on your own server, searchable down to the text in them, shared with the people you choose. Web app and mobile app.

Status: milestones M0–M6 are built (files, search, sharing, the mobile app and operations). The design is in [docs/design.md](docs/design.md).

## Run it

You need a 64-bit Linux machine with Docker and Compose v2, and an OpenID Connect identity provider for sign-in.

1. Take `docker-compose.yml` and `env.example` from the [latest release](https://github.com/elmaxe/dokumentsystem/releases/latest), and rename `env.example` to `.env`.
2. Fill in `.env`: the database password, your user and group ids, where files are kept, the public address and the sign-in values.
3. Run `docker compose up -d`.

The guides in [docs/guide](docs/guide/README.md) cover each step, plus [configuration](docs/guide/configuration.md), [backup and restore](docs/guide/backup-and-restore.md), [upgrades](docs/guide/upgrade.md), the [command line](docs/guide/cli.md) and [telemetry](docs/guide/telemetry.md).

## Develop

Requirements: .NET 10 SDK, Node 22.18 or later with pnpm (`corepack enable`), and Docker.

```sh
pnpm install
dotnet tool restore
dotnet run --project src/Dokument.AppHost
```

The Aspire dashboard opens with Postgres (built from `docker/postgres`), Keycloak, the server, a worker and the Vite dev server. Local files go to `.data/`. Open http://localhost:5173 and sign in as `alice`/`alice` (admin), `bob`/`bob` or `carol`/`carol`. pgAdmin is at http://localhost:5050, and the API reference (Scalar) is at http://localhost:5173/scalar/; the dashboard links both. In Scalar, **Authorize** signs in at Keycloak with the same test users, and its requests then carry a bearer session from `POST /api/v1/auth/token`.

To try the mobile app against this, put the phone on the same network and type the address the dashboard lists as **Server address for the app** on the web resource, e.g. `http://192.168.1.20:5173`. Run the app as a development build (`pnpm --filter @dokument/mobile android` or `ios`), not in Expo Go, which can't receive the sign-in redirect. Only a development build accepts a plain http server address. If the dashboard guesses the wrong network, start with `dotnet run --project src/Dokument.AppHost -- --LanHost=192.168.1.20`, and if the phone still can't connect, allow ports 5173 and 8180 through this machine's firewall.

The worker runs from the app's Docker image (its `runtime` stage, without the web UI), so exiftool, Tesseract and libvips come with it and nothing more needs installing. Aspire rebuilds the image on each start, which takes a minute or two after a change to the worker code.

To debug the worker, run it as a project instead with `dotnet run --project src/Dokument.AppHost -- --WorkerOnHost=true`. It then needs the tools on your machine:

- Debian or Ubuntu: `sudo apt install libimage-exiftool-perl tesseract-ocr tesseract-ocr-swe tesseract-ocr-eng`
- macOS: `brew install exiftool tesseract tesseract-lang`
- Windows: `winget install OliverBetz.ExifTool UB-Mannheim.TesseractOCR`, and tick Swedish under additional languages in the Tesseract installer. That installer doesn't add Tesseract to PATH, so either add `C:\Program Files\Tesseract-OCR` to PATH or set `Worker__TesseractCommand` to the full path of `tesseract.exe`. `Worker__ExifToolCommand` does the same for exiftool.

Without the tools the worker still runs. It logs a warning and skips what the missing tool would have read, then reads those files on the first start after the tool is installed.

The integration tests run against our Postgres image, so build it once first: `docker build -t dokumentsystem-postgres:ci docker/postgres`.

| Task | Command |
| --- | --- |
| Build and test .NET | `dotnet build` · `dotnet test` |
| Format the C# code (CSharpier, checked in CI) | `dotnet csharpier format .` |
| Lint, typecheck, test, build the web side | `pnpm lint` · `pnpm typecheck` · `pnpm test` · `pnpm build` |
| Browse the UI components and the clickable mockup (Storybook) | `pnpm --filter @dokument/ui dev`, then open http://localhost:6006 |
| Refresh the API client after an endpoint change | `dotnet build` then `pnpm --filter @dokument/api generate` |
| Add a migration | `dotnet ef migrations add <Name> -p src/Dokument.Infrastructure -s src/Dokument.Host -o Persistence/Migrations` |

Design tokens live in `docs/design-system/tokens.json` and are built by `packages/tokens`. Don't edit the generated files in `packages/tokens/dist`.

## License

[AGPL-3.0](LICENSE)
