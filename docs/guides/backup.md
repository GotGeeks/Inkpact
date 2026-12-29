# Backup and restore

What to copy, how to copy it, and how to put it back. Set this up on the first day, and try the restore once.

## What there is to back up

Everything is in two places, and they belong together:

- **The database:** all pages, versions and accounts.
- **The folder `/data`:** the pictures and files, the keys that keep people signed in, and copies of the database.

Inkpact writes a copy of the database into `/data/backups` every day, and keeps the newest seven. So **a copy of `/data` is a complete backup**, with the notes of at most a day ago.

> [!IMPORTANT]
> Those copies are on the same disk as your notes. When the disk breaks, both are gone. Copy `/data` to another disk or another machine every day.

![The page with backups: when each was made, how large it is, and the button for making one now](../screenshots/desktop-admin-backups.webp)

**Administration → Backups** shows the copies on the server and says when one failed. **Back up now** makes one right away.

## Make a backup

In the folder with `docker-compose.yml`:

```bash
docker compose exec -T app tar -C /data --exclude=./imports -cf - . > inkpact-$(date +%F).tar
```

This is one file with everything in it. Nobody has to stop working. For the notes of this very minute, choose **Back up now** first.

**On Unraid,** or when `/data` is a folder on your server, copy that folder with the backup program you already use.

### Without the daily copy

If you turned that off with `Backup__Daily`, make a copy of the database yourself. These two files belong together:

```bash
docker compose exec -T postgres pg_dump -U inkpact --format=custom inkpact > inkpact.dump
docker compose exec -T app tar -C /data --exclude=./imports --exclude='./backups/*-daily.dump' --exclude='./backups/*-manual.dump' --exclude='./backups/*.partial' -cf - . > data.tar
```

To restore them, use `data.tar` in step 2 below, and this as step 3:

```bash
docker compose exec -T postgres pg_restore -U inkpact -d inkpact --no-owner --role inkpact < inkpact.dump
```

### Every day, by itself

Save this as `inkpact-backup.sh`, with your own two folders. It keeps the last 14 backups:

```bash
#!/bin/bash
set -euo pipefail
cd /opt/inkpact                  # the folder with docker-compose.yml
target=/mnt/backup/inkpact       # a folder on another disk
mkdir -p "$target"
file="$target/inkpact-$(date +%F).tar"
docker compose exec -T app tar -C /data --exclude=./imports -cf - . > "$file.partial"
mv "$file.partial" "$file"
ls -1 "$target"/inkpact-*.tar | head -n -14 | xargs -r rm --
```

Run it every night with cron: `0 4 * * * /opt/inkpact/inkpact-backup.sh`. On Unraid, the User Scripts plugin does this.

> [!WARNING]
> Nothing in a backup is encrypted: whoever finds it can read every note. Encrypt what you keep elsewhere.

## Restore

You need the backup, `docker-compose.yml` and `.env`. Use the same version of Inkpact as before or a newer one. In the folder with those files:

```bash
# 1. The database alone. On a new machine it is empty.
docker compose up -d --wait postgres

# 2. The files.
docker compose run --rm --no-deps -T --entrypoint tar app -C /data -xf - < inkpact-2027-01-31.tar

# 3. The newest copy of the database that is in there.
docker compose run --rm --no-deps -T --entrypoint sh app -c 'cat "$(ls -1 /data/backups/inkpact-*.dump | tail -n 1)"' \
  | docker compose exec -T postgres pg_restore -U inkpact -d inkpact --no-owner --role inkpact

# 4. Inkpact itself.
docker compose up -d
```

If `/data` is a folder on your server, put the folder back instead of step 2, and give it to user 1654: `chown -R 1654:1654 <folder>`.

### On a machine where Inkpact already ran

The database has to be empty. This empties it, so be sure that you have the backup:

```bash
docker compose stop app
docker compose exec -T postgres dropdb -U inkpact --maintenance-db=postgres inkpact
docker compose exec -T postgres createdb -U inkpact --maintenance-db=postgres inkpact
```

Then follow the steps above.

### Another day than the newest

See which copies there are, and put the name of the one you want in step 3, instead of the part with `ls`:

```bash
docker compose run --rm --no-deps --entrypoint ls app -l /data/backups
```

> [!IMPORTANT]
> Going back more than a few weeks? First set `Trash__RetentionDays` and `Attachments__KeepUnusedDays` to `0`. Otherwise Inkpact deletes what was in the trash back then, 10 minutes after it starts. Remove both settings when you know which copy you stay with.

### On Unraid

Put the appdata folder back, and start only the PostgreSQL container. Make the user and the empty database in it, as in [step 1](unraid.md#1-postgresql). Then load the newest copy in the Unraid terminal, with the address and the password of your database:

```bash
docker run --rm -v /mnt/user/appdata/inkpact:/data -e PGPASSWORD='...' --entrypoint sh ghcr.io/gotgeeks/inkpact:latest \
  -c 'pg_restore --no-owner -h 192.168.1.10 -U inkpact -d inkpact "$(ls -1 /data/backups/inkpact-*.dump | tail -n 1)"'
```

Start Inkpact after that. With a [PostgreSQL you already run](own-postgresql.md) and the script, `deploy/inkpact.sh restore --from-data` does the same.

### Check that it worked

1. `curl http://<address>:8080/api/health/ready` says `"status":"ok"`.
2. You can sign in.
3. A page with a picture shows the picture.
4. Search finds a word from a note.

Everything written after the backup was made is gone. What someone typed without a connection still comes in when their device connects again.

## Good to know

- **The first copy** is made a minute after the first account, and then one whenever the newest is a day old.
- **When one fails,** the good ones stay, the administrator's page says why, and Inkpact tries again every hour. It needs room for twice the last copy. [Troubleshooting](troubleshooting.md#backups) lists the reasons.
- **Before an update that changes the database,** Inkpact makes an extra copy, called `inkpact-<time>-before-<name>.dump`. Those are never removed. [Updating](updating.md#the-copies-before-an-update) says how to clean them up.
- **What you delete for good** is still in the copies from before that: for a week in the daily ones, and as long as you keep your own backups.
- **A copy from over a month ago can name pictures that are gone,** because Inkpact removes files that no page has had for 30 days. The `.tar` files of this page have the files of the same day in them, so they are always complete.
- **Copies from before version 0.17** have the sessions of that time in a form that can still be used, together with `/data/keys`. Delete them when you no longer need them.

## An export is not a backup

[Export everything](export.md) gives you readable files, but no accounts, versions or trash. You cannot restore a server from it. It is a good second safety net, though: it needs no Inkpact at all.
