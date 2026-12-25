# Upgrade

Each release is listed on the [releases page](https://github.com/elmaxe/dokumentsystem/releases) with what changed. Images are tagged with the full version (`1.2.0`) and the minor version (`1.2`, which moves to each patch release). `edge` is the newest build of `main` and can break at any time.

## Steps

1. Read the release notes, especially anything that says to change `.env` or `docker-compose.yml`. Each release has its own `docker-compose.yml` and `env.example`; compare them with yours.
2. Back up the database:

   ```sh
   docker compose exec worker dotnet /app/dokument.dll backup
   ```

3. Set `DOKUMENT_VERSION` in `.env` to the new version, then:

   ```sh
   docker compose pull
   docker compose up -d
   ```

The server updates the database when it starts, before it answers requests; the worker waits for it. `docker compose ps` shows the server as healthy when it's done. Look at Admin › System afterwards: it shows the version that is running, and whether backups, file checks and the services are working.

## Going back

A newer version may have changed the database in a way the older one can't read, so going back means restoring the backup from step 2:

1. Set `DOKUMENT_VERSION` back to the old version.
2. Restore that backup as in [Backup and restore](backup-and-restore.md#restore), using that version.

Files uploaded since the upgrade stay in the originals folder but aren't in the restored database; the file check lists them as extra files.

## PostgreSQL

The database runs in our own PostgreSQL image (`dokumentsystem-postgres`, with the pg_search and VectorChord extensions), tagged with the same version as the app. A release that moves to a new major PostgreSQL version says so in its notes, with the steps: usually a backup, a fresh database folder and a restore.
