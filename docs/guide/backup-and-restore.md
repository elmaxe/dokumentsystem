# Backup and restore

## What to back up

| Folder | Back it up? |
| --- | --- |
| `ORIGINALS_LOCATION` | **Yes.** Everyone's files. Without them nothing can be restored. |
| `BACKUP_LOCATION` | **Yes.** The database backups, which hold folder structure, names, sharing, tags and text. |
| `EXPORT_LOCATION` | Optional. Readable copies of the files; handy, but made again from the originals. |
| `DERIVED_LOCATION` | No. Thumbnails and previews are made again. |
| `DB_DATA_LOCATION` | No. Copying a running database's files gives a broken copy; use the backups instead. |

A backup on the same disk is not a backup. Follow **3-2-1**: three copies, on two kinds of storage, one of them somewhere else. For example, snapshots of the data folders (ZFS, Btrfs) plus a nightly copy to another machine or a cloud bucket with restic, Borg, rclone or your NAS's own backup tool.

Copy the database backup and the originals together, **database first**: start the off-site copy after the nightly database backup has finished (03:00 by default). Files added between the two are then only extra files, which the file check lists and an admin can remove. Files missing from the originals are real losses.

## The built-in database backups

Admin › Storage › Backups runs `pg_dump` every day at 03:00 by default and keeps the last 14. Each backup is two files in `BACKUP_LOCATION`:

- `dokument-YYYYMMDD-HHMMSS.dump`: the whole database, in PostgreSQL's custom format.
- `manifest-YYYYMMDD-HHMMSS.jsonl.gz`: every file's name, folder, owner and versions, as plain JSON lines. If the database is ever lost, this list and the originals are enough to get every file back with its name and folder (see [the last section](#without-a-database-backup)).

The schedule, the time and how many to keep are on the same page, with "Back up now". A failed backup shows as a red banner on every admin page until a later one succeeds. To back up from the command line, e.g. before an upgrade:

```sh
docker compose exec worker dotnet /app/dokument.dll backup
```

## The file check

Admin › Storage › File check makes sure every stored file is still there and unchanged: a quick check (each file there at its size) every Sunday, and a full one (each file's SHA-256) on the first Sunday of the month. Problems show as a banner on the admin pages. Run it after a restore, or whenever you've moved the data folders.

## Restore

To restore onto a new machine, install Dokumentsystem as in [Install](install.md) with the same `.env`, put the originals back in `ORIGINALS_LOCATION` and the backups in `BACKUP_LOCATION`, and then:

1. Stop the server and worker, and keep PostgreSQL running:

   ```sh
   docker compose stop server worker
   ```

2. Start from an empty database. On a new install it is already empty; otherwise drop and recreate it:

   ```sh
   docker compose exec postgres dropdb -U dokument dokument
   docker compose exec postgres createdb -U dokument dokument
   ```

3. Restore the newest dump, leaving out the search indexes. pg_search writes them into a dump in a form it can't read back, and the server makes them again by itself:

   ```sh
   dump=backups/dokument-20261225-030000.dump   # the file to restore, in BACKUP_LOCATION
   docker compose exec -T postgres pg_restore --list < "$dump" | grep -v _bm25 > restore.list
   docker compose cp restore.list postgres:/tmp/restore.list
   docker compose exec -T postgres pg_restore -U dokument --no-owner --exit-on-error \
     --use-list=/tmp/restore.list --dbname=dokument < "$dump"
   ```

   These commands use the default database and user, `dokument`; use your `DB_DATABASE` and `DB_USERNAME` if you changed them.

4. Start everything again. The server notices the missing search indexes and makes them (this takes a while on a big library), then carries on as usual:

   ```sh
   docker compose up -d
   ```

5. Run a full file check to see that every file is there:

   ```sh
   docker compose exec worker dotnet /app/dokument.dll integrity-check --content
   ```

Use the same version of Dokumentsystem as made the backup, or a newer one: a newer server updates the database when it starts. An older one can't read a newer database.

## Without a database backup

If the database is gone and no dump works, the newest name list still gives back every file with its name and folder, from the originals:

```sh
docker compose exec worker dotnet /app/dokument.dll export \
  --manifest /data/backups/manifest-20261225-030000.jsonl.gz --to /data/exports --versions
```

This writes one folder per person into the export folder (`EXPORT_LOCATION`), which can then be uploaded into a fresh install. Sharing, tags and text corrections are lost this way; the files are not.
