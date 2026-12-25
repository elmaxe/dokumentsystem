# Command line

The image has a few commands for jobs that are easier from a terminal. Run them in the worker container, which has the backups and export folders and only reads the originals:

```sh
docker compose exec worker dotnet /app/dokument.dll <command> [options]
```

They use the same code as the Admin pages, and what they do shows up there too.

## `backup`

Backs up the database now, as the schedule does, and prints where the files went. Exits 0 on success and 1 when the backup failed, with the reason.

## `integrity-check [--content]`

Runs the file check now. Without `--content` it makes sure every stored file is there at the right size; with it, it also reads every file and compares its SHA-256, which takes a while on a big library. It prints what it found and exits 0 when nothing is missing or changed, 1 when something is, and 2 when it couldn't run. Extra files it finds are removed from Admin › Storage › File check, not from here.

## `export [--user EMAIL] [--to FOLDER] [--versions] [--manifest FILE]`

Copies people's files out as ordinary folders, one per person named by their email, with their real names and dates.

| Option | What it does |
| --- | --- |
| `--user EMAIL` | Only this person. Without it, everyone. |
| `--to FOLDER` | Where to write, inside the container. Without it, the export folder (`EXPORT_LOCATION`, mounted at `/data/exports`). |
| `--versions` | Also old versions, in a `.versions` folder beside each file. |
| `--manifest FILE` | Read names and folders from a backup's name list instead of the database, e.g. when the database is lost. Needs `--to`. |

Running it again only copies what changed, and removes files it wrote earlier that are gone now; it leaves anything else in the folder alone. Exits 0 when every file was written, 1 when some couldn't be because their stored copy is missing (each is listed), and 2 when it couldn't run.

## `healthcheck`

Exits 0 when the server answers `/health/ready`. The image's Docker health check uses it.
