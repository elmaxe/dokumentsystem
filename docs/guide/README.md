# Running Dokumentsystem

Guides for the people who run a Dokumentsystem server. For how it works inside, see the [design document](../design.md).

- [Install](install.md): Docker Compose, the `.env` file, sign-in and a reverse proxy.
- [Configuration](configuration.md): every setting in `.env`, and what is set in the app instead.
- [Backup and restore](backup-and-restore.md): what to back up, how the built-in backups work, and how to restore.
- [Upgrade](upgrade.md): moving to a new version, and back.
- [Command line](cli.md): `backup`, `integrity-check`, `export` and `healthcheck` inside the container.
- [Telemetry](telemetry.md): traces, metrics and logs over OpenTelemetry, or a Prometheus `/metrics` port.
