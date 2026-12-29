# Self-hosting Inkpact

Inkpact runs as two containers: the app (server, web client and the Yjs sidecar in one image) and PostgreSQL 18. The image is published to GitHub's container registry for amd64 and arm64.

> `latest` is the newest release, and what the compose file uses. `edge` is the latest merge to main: expect rough edges there.

## Start it

1. Make a folder, and copy `deploy/docker-compose.yml` and `deploy/.env.example` into it. Rename the second to `.env`.
2. Fill in `POSTGRES_PASSWORD` and `AUTH_SETUP_CODE` in `.env` (any long random strings, for example `openssl rand -base64 24`). The compose file refuses to start without them.
3. `docker compose up -d`
4. Open `http://<host>:8080`. The setup page asks for the setup code and creates the administrator. It closes for good once the first account exists; you can then remove `AUTH_SETUP_CODE` from `.env`.

The app container has a read-only root filesystem, no extra privileges and runs as a non-root user (UID 1654). Only two places are writable: the `inkpact-data` volume at `/data`, and a temporary `/tmp`.

## Install and use pages offline

Serve Inkpact over **HTTPS** to install it or use its offline app shell. Browsers make an exception for `localhost`, but plain HTTP to a LAN address is not a secure context: Inkpact remains usable online there without promising installation or offline reloads. A browser that supports installation may offer it; on iPhone, use Safari's **Add to Home Screen** instead.

First visit Inkpact online and open the pages you want available. After the app shell and a page have been saved on the device, you can reload that page's URL offline, edit it and reconnect later. The same goes for a server that is down behind a reverse proxy: the app takes the proxy's own 404, 502, 503 or 504 page as "server not reachable" and opens the saved pages. The status distinguishes changes saved on this device from changes confirmed by the server. Keep the tab open if local storage reports a failure and the server has not confirmed the changes. Tree browsing, search, login, page management, imports and attachment uploads need the server; attachment files themselves are not stored for offline use.

**Signing a device out from another one does not remove the pages saved on it,** and they are not encrypted: lock your phone, and encrypt your laptop's disk.

The browser stores page content and recovery copies in IndexedDB, partitioned by the last authenticated account, workspace and page. Signing out clears the active offline account and removes that account's cached pages that the server already has. Pages with edits the server has not confirmed, and recovery copies, stay on the device, because removing them would lose work; after an account switch they remain partitioned and are withheld until the original account is revalidated. The account marker selects local data and does **not** grant server access. Browser-profile access can expose cached notes: this storage is not encrypted by Inkpact. If the browser reports that it could not clear the account marker, do not share that profile.

Browser storage is not a backup. Browsers may deny or evict it, private browsing may clear it, and installed apps or other browser profiles may have separate storage. Inkpact requests persistent storage where supported, but the browser decides whether to grant it. It keeps at most 40 server-confirmed cached pages without pending recovery copies across the profile; older ones must be opened online again. Pages with unconfirmed edits and recovery copies are retained, so local storage can still grow. Back up the server as described below, and sync edits and resolve recovery copies before clearing site data or removing the app.

Application updates do not force open tabs to reload. When an update is ready, Inkpact says so and offers **Update now** once nothing waits to reach the server; it updates only when that is the only Inkpact tab (another tab still runs the old version and needs its files), otherwise it asks you to close the others. Old shell caches are retained while any other Inkpact window is open, including a first-visit tab not yet controlled by a worker, and cleaned up when the update activates without them. Closing all Inkpact tabs and opening the app again also updates it.

## Reminders on your devices

To-dos can also remind you by mail, see [Mail](#mail). On a device they remind you through **web push**: the browser's own notifications, which arrive with Inkpact closed. They need HTTPS (as installing does) and a server that can reach the browsers' push services over HTTPS: `fcm.googleapis.com` (Chrome, Edge and other Chromium browsers), `updates.push.services.mozilla.com` (Firefox), `web.push.apple.com` (Safari) and `*.notify.windows.com`. On an iPhone or iPad, push works only in the app added to the home screen. A device takes reminders once someone turns them on in its settings, and stops when it signs out.

Two settings, both optional:

- `Push__Subject`: an address the push services can reach you by, `mailto:you@example.org` or an `https://` page. Without it, the server names itself by the address the device used. Apple refuses `localhost`.
- `Push__AllowedHosts__0`, `__1` and so on: the push services the server may send to. A list you set replaces the four above, so it can also leave one out. `*.example.org` allows any host below example.org.

## Backup and restore

Two things hold everything, and they belong together: a page refers to its files by id, and a file is only found again through the database.

- **The database** (`inkpact-db`, the Postgres volume): all notes and accounts.
- **`/data`** (`inkpact-data`): the files added to pages (`/data/attachments`), the keys that protect sign-in sessions (`/data/keys`; lose them and everyone signs in again) and the dumps of the database: one a day, and one before each migration (`/data/backups`). `/data/imports` only holds an export while it is being imported and is left out.

Browser storage (the offline copies) is not a backup.

**Whoever finds a backup can read every note in it,** as nothing in it is encrypted: encrypt what you keep elsewhere. They cannot sign in to your server with it, with one exception: **dumps from before the migration `HashSessionKeys`.** Together with `/data/keys`, those still open every session that was open then and has not ended since. The dump that the app makes just before that migration is one of them, and it [stays until you delete it](#the-dumps-before-a-migration). So once the new version has run well for a while, delete that dump and the ones before it, also from your copies. If someone else may have one, **Sign out everywhere** for each person under **Administration → People** ends those sessions.

### What the app does by itself

**Every day the app writes a dump of the database to `/data/backups`** and keeps the newest seven. So **a copy of `/data` is a whole backup**: the files, the keys, and the database of at most about a day ago. Copy that folder to another disk or machine every day, with whatever you use for backups already; on Unraid, a backup of the appdata folder is enough.

**The dumps alone are not a backup.** They are on the same disk as everything else, and go with it.

- The first one is made a minute after the first account, and then one whenever the newest is a day old. It is made while everyone works on. Only the user the app runs as (UID 1654) can read it: it holds all notes and the password hashes.
- One is only there under its own name (`inkpact-<time>-daily.dump`) once it is complete. While it is being made, or when that was cut off, it ends in `.partial`; the app removes what was left over.
- **When it fails,** the good ones stay, the log says why, and the app tries again every hour. It does not start one when the disk has less room than twice the last dump (or, for the first one, than the size of the database).

  | In the log | What to do |
  | --- | --- |
  | `the disk has ... bytes free` | Make room, or keep fewer (`Backup__Keep`): the ones too many go at the next look |
  | `the folder of the dumps cannot be used` | The folder must belong to UID 1654: `chown -R 1654:1654` on it |
  | `dump_failed` | The database was away, the disk filled up meanwhile, or the database is newer than PostgreSQL 19. To see what `pg_dump` says itself: `docker compose exec app pg_dump -h postgres -U inkpact -d inkpact -f /dev/null` (it asks for the password) |
  | `tool_missing` | The app does not run from its image, and there is no `pg_dump` |

- **The administrator's page** (Administration → Backups, in the account menu) lists the dumps, says why the last one failed, and has **Back up now**. Those you make there are a kind of their own: they do not push out the daily ones. There is no download and no restore on the page, on purpose: a dump holds everyone's notes, and whoever steals a session should not get those.
- **Settings:** `Backup__Daily` (`true`; `false` turns it off) and `Backup__Keep` (`7`; `0` keeps them all).

### What you delete for good is in the dumps a little longer

Every dump holds the whole database, so a page that was [deleted for good](#the-trash) is still in the dumps from before that: a week with the default of seven daily dumps, and for as long as you keep your own backups. The app never removes the dumps before a migration, or a copy you made outside it. Of those made with **Back up now** the newest seven stay, however old they are. If something has to be gone everywhere, delete those too.

**Before you restore a dump of weeks ago, set `Trash__RetentionDays` to `0`.** What was in the trash then has been there for longer than 30 days by now, and the app would delete it 10 minutes after it starts. Set `Attachments__KeepUnusedDays` to `0` as well: the old dump does not know which files were added since, and a newer dump, if you want to go back to that one, may need them. Take back what you need, and remove both settings again once you know which dump you stay with.

**A dump that is older than about a month can name pictures that are gone.** The app [removes files](#attachments) that no page has had for 30 days. The daily dumps in `/data/backups` and those made with **Back up now** are safe: a file that one of them may need stays as long as it does. A dump from before a migration does not keep files, and the app does not know of the copies you have elsewhere. So keep `/data/attachments` with each copy of a dump, and put it back together with it.

### Backing up at a moment you choose

For a backup of right now, or when you turned the daily dump off. Run these in the folder with `docker-compose.yml`, while the app runs. `pg_dump` reads one consistent state of the database, so nobody has to stop working.

```bash
mkdir -p backup
docker compose exec -T postgres pg_dump -U inkpact --format=custom inkpact > backup/inkpact.dump
docker compose exec -T app tar -C /data --exclude=./imports --exclude='./backups/*-daily.dump' --exclude='./backups/*-manual.dump' --exclude='./backups/*.partial' -cf - . > backup/data.tar
```

The app's own dumps are left out: there is a newer one next to it. Copy the folder somewhere else than the disk Inkpact is on. A script that keeps the last 14:

```bash
#!/bin/bash
set -euo pipefail
cd /mnt/user/appdata/inkpact            # the folder with docker-compose.yml
target="/mnt/user/backups/inkpact/$(date +%Y-%m-%d)"
mkdir -p "$target"
docker compose exec -T postgres pg_dump -U inkpact --format=custom inkpact > "$target/inkpact.dump"
docker compose exec -T app tar -C /data --exclude=./imports --exclude='./backups/*-daily.dump' --exclude='./backups/*-manual.dump' --exclude='./backups/*.partial' -cf - . > "$target/data.tar"
ls -1d /mnt/user/backups/inkpact/*/ | head -n -14 | xargs -r rm -rf
```

Schedule it with cron (`0 3 * * * /path/to/inkpact-backup.sh`), or on Unraid with the User Scripts plugin (add the script, schedule "Daily").

With a PostgreSQL you already run, `deploy/inkpact.sh backup [folder]` does the same two steps (into `deploy/backups/<time>` when no folder is named), and checks that both files can be read. **Backups it made before version 0.16 can be broken:** newer versions of Docker Compose put the text of a build in front of both files. `head -c 5 inkpact.dump` must say `PGDMP`; if it does not, make a new one.

### Restoring

Use the same version of Inkpact that made the backup, or a newer one. A newer one migrates the database when it starts (and writes its own dump first). The database you restore into must be empty.

**From a copy of `/data`:** put the folder back where it was (it must belong to UID 1654), or into the volume as below. Then load the newest dump that is in it:

```bash
docker compose up -d --wait postgres      # the database alone; on a new machine it is empty
docker compose run --rm --no-deps -T --entrypoint sh app -c 'cat "$(ls -1 /data/backups/inkpact-*.dump | tail -n 1)"' \
  | docker compose exec -T postgres pg_restore -U inkpact -d inkpact --no-owner --role inkpact
docker compose up -d
```

`docker compose run --rm --no-deps --entrypoint ls app -l /data/backups` shows which there are, with their sizes. For another one than the newest, name it instead of the `$(...)`: when you used the app with a new account before you restored, the newest can be a dump of that. With the Unraid template, start only the PostgreSQL container, make the user and the empty database in it (step 1 under "Unraid"), and run this in the Unraid terminal, with the address and the password of your database; then start Inkpact:

```bash
docker run --rm -v /mnt/user/appdata/inkpact:/data -e PGPASSWORD='...' --entrypoint sh ghcr.io/gotgeeks/inkpact:latest \
  -c 'pg_restore --no-owner -h 192.168.1.10 -U inkpact -d inkpact "$(ls -1 /data/backups/inkpact-*.dump | tail -n 1)"'
```

**From `inkpact.dump` and `data.tar`:**

```bash
docker compose up -d --wait postgres
docker compose run --rm --no-deps -T --entrypoint tar app -C /data -xf - < backup/data.tar
docker compose exec -T postgres pg_restore -U inkpact -d inkpact --no-owner --role inkpact < backup/inkpact.dump
docker compose up -d
```

On a machine where Inkpact has already run, the database is not empty. Stop the app and empty it first, then run the commands above:

```bash
docker compose stop app
docker compose exec -T postgres dropdb -U inkpact --maintenance-db=postgres inkpact
docker compose exec -T postgres createdb -U inkpact --maintenance-db=postgres inkpact
```

With a PostgreSQL you already run: `deploy/inkpact.sh restore <folder>`, or `deploy/inkpact.sh restore --from-data [dump]` after you put a copy of the data folder back (it takes the newest dump when you name none). It stops the app, refuses a database that is not empty (it never overwrites one), restores and starts the app.

**What a restore loses:** everything written after the backup was made. People stay signed in when `/data` was restored with it; without the keys in `/data/keys`, everyone signs in again. Offline edits on a device that the server had not received yet are sent when that device reconnects.

**Checking it worked:** `curl http://<host>:8080/api/health/ready` says `"status":"ok"`, you can sign in, a page with a picture shows it, and search finds a word from a note.

The CI of this repository follows these commands on every image it builds (`deploy/test-backup-restore.sh`): it makes a page with a tag and a file, copies `/data`, removes the volumes, restores and checks that all of it is there; and then once more with `inkpact.dump` and `data.tar`.

### The dumps before a migration

Before a new version changes the database, the app writes a dump to `/data/backups` (`inkpact-<time>-before-<migration>.dump`). These are never removed. They are part of `data.tar`, so they make each backup larger; delete the old ones when the version after them has run well for a while:

```bash
docker compose exec app sh -c 'ls -1t /data/backups/*-before-*.dump | tail -n +4 | xargs -r rm --'   # keeps the newest three
```

## Health and logs

- **`GET /api/health`** says whether the app's process answers. It reads nothing, so it is the check for "is it up".
- **`GET /api/health/ready`** says whether it can do its work: `{"status":"ok","checks":{"database":"ok","sidecar":"ok"}}`. `degraded` (still `200`) means the part that reads the content of notes is not running: editing and sync go on, while search text, links and imports wait until it is back. `unhealthy` (`503`) means the database does not answer or is waiting for a migration. The answer says nothing else about the server, and is kept for five seconds.

The container's own health check uses the second one, so `docker ps` and Unraid's Docker tab show **unhealthy** when the database is gone. Docker does not restart an unhealthy container; the state is there for you to see. The check waits five minutes after a start, so the dump before a migration of a large library does not count against it.

**The log** (`docker compose logs app`, or Unraid's log viewer) has one line per entry, with the time in UTC. For a log collector (Loki, Graylog), set `Logging__Console__FormatterName: json` on the app: one JSON object per entry. A log line holds ids, counts, codes and durations, never the content of a note, a title, a search, a file name, an address someone typed, or a password. The one exception is the setup code, which is written to the log while there is no account yet. How long logs are kept is Docker's setting (its log driver), not Inkpact's.

**The audit log** (logins, failed logins, exports, password resets) is a table in the database. Events older than 365 days are deleted once a day. `Audit__RetentionDays` changes that; `0` keeps everything. The administrator reads it in the app (Administration → Security log).

**The administrator's page** says it too when the content part is not running, a backup failed or the disk gets full (see "The administrator's page").

## Metrics

If you run [Prometheus](https://prometheus.io), Inkpact can give it numbers about itself: how long requests, searches and the database take, who is connected, how compaction is doing, reminders and mail, and memory. It is off until you set a token:

```yaml
      Metrics__Token: <what openssl rand -hex 32 gives you>
```

The token is at least 16 characters long; a shorter one stops the app, with a line in the log. After a restart, `/metrics` answers whoever sends it. Without the setting that address does not exist, and being signed in does not open it, not even as the administrator.

In Prometheus' configuration:

```yaml
scrape_configs:
  - job_name: inkpact
    authorization:
      credentials: <the token>
    static_configs:
      - targets: ['app:8080']
```

`app:8080` is the container on a Docker network that Prometheus is in too. From elsewhere, use your own address with `scheme: https`, so that the token is not sent in the clear.

**What is in it:** counts, durations and sizes. Never a title, a name, an address, an id or a search. Prometheus shows an explanation with each name; they all begin with `inkpact_`. Reading them asks the database nothing, so they are there when the database is slow or away. They start at zero when the app starts.

**The numbers to watch,** next to what Inkpact aims for:

| Question | In Prometheus | Aim |
| --- | --- | --- |
| How long does a search take? | `histogram_quantile(0.95, sum by (le) (rate(inkpact_http_request_duration_seconds_bucket{area="search"}[1h])))` | under 0.2 s |
| How long does opening a page take the server? | `histogram_quantile(0.95, sum by (le) (rate(inkpact_page_open_duration_seconds_bucket[1h])))` | well under 0.5 s: the browser and the network come on top |
| How long does a change take to go on to the others? | `histogram_quantile(0.95, sum by (le) (rate(inkpact_sync_update_duration_seconds_bucket[1h])))` | well under 1 s, for the same reason |
| How much memory is in use? | `inkpact_memory_bytes + inkpact_sidecar_memory_bytes` | under 500 MB when nobody works |
| Does the part that reads pages keep running? | `inkpact_sidecar_up` and `increase(inkpact_sidecar_starts_total[1d])` | 1, and 0 |
| Does compaction keep up? | `inkpact_updates_waiting` and `increase(inkpact_compactions_total{outcome="failed"}[1d])` | goes back down when nobody writes, and 0 |

## Adding people

Inkpact does not mail invites. You invite someone with a link: open the workspace, go to **Settings → Workspace → Invite someone**, enter their address and a role (an editor reads and changes pages, a viewer only reads them), and choose **Create invite link**.

- **The link is a key.** Send it as you would send a password, in a message only they read. It works once, only for that address, for seven days, and it is shown only once. **Open invites**, below the form, lists the invites that can still be used; **Revoke** makes a link useless at once.
- **The link's key stands after the `#`,** which a browser does not send, so your proxy's log does not have it. Links made before this version still have it in the address. They work until they are used or a week old. If others can read that log, revoke those and make new ones.
- **Someone without an account** makes one on the link's page: their name and a password (the address is the invite's). With an identity provider set, they can continue with that instead of a password (see "Signing in with Authentik, Authelia or Keycloak"). They get their own private workspace too, and the shared one opens.
- **Someone with an account** signs in from the link's page and joins. Signed in as another account, the page says which address the invite is for.
- **Only the administrator invites someone new.** Anyone who owns a workspace can invite people who already have an account here; an invite for an address without an account needs the administrator. The answer tells an owner whether an address has an account on your server, which is acceptable because every owner is someone you let in.

Making, revoking and accepting invites are in the audit log, with the workspace.

## Deleting a workspace or an account

**A workspace:** its owner finds **Delete this workspace** at the end of **Settings → Workspace**. It asks for the workspace's name, says how many pages go, and offers the export first; while that is being made, the workspace stays. It is gone at once for everyone, with its history and what was shared of it; its files go [a while later](#attachments). Nothing undoes it, except a [dump](#what-you-delete-for-good-is-in-the-dumps-a-little-longer) from before. The last workspace that someone owns stays: make another one first.

**Handing one over:** the owner chooses **Hand over** beside a member. That person is the owner at once and is not asked first; the old owner stays as an editor. The files in it count for the new owner from then on.

**An account:** someone deletes their own under **Settings → Account**, with their password. You can delete anyone's under **Administration → People**, also that of someone who has no password. Your own account, the administrator's, cannot be deleted.

- **Workspaces that nobody else is in** go with it, with everything in them, also what was shared with others by page or by link.
- **Workspaces with other members** stay, and the editor who has been in it the longest becomes the owner; without an editor, the viewer who has. Hand it over first when it should be someone else.
- **What they wrote in workspaces that stay** is kept, without their name: the history says "a deleted account". What they shared there themselves stops being shared.
- **The question says what goes,** with the number of pages. As the administrator you see numbers only, not which workspaces someone has.
- **To only keep someone out,** block them: that deletes nothing and can be undone.
- **What still has the account:** the daily dumps, for a week by default, and the line in the security log that says which address was deleted. The address can be invited again, for a new and empty account.

Neither works while an import is running in a workspace that would go.

## The administrator's page

Whoever made the first account finds **Administration** in the account menu. It has a dot when something needs you: a backup that failed or did not come, a disk that gets full, the part that reads pages being away, mail that does not go out, or changes and pages that Inkpact could not handle. The app looks once per session, and again whenever you open the page. It does not send a message; for that, let a monitor watch `/api/health/ready`, or use the [metrics](#metrics).

- **People:** every account, when it was last used, and how it signs in. **Sign out everywhere** ends someone's sessions; they can sign in again.
- **Block** does more: the person is out on every device within seconds, and does not get in again with a password, the identity provider or a link they made themselves. Their share links and open invites stop working. Their notes stay, and so does what they shared with people who have an account. **Unblock** gives everything back. A device that is offline keeps its copy until it reaches the server.
- **Mail a link for a new password** sends it to that person's own address, once you [set up mail](#mail). You never see the link.
- **Limit on files** gives one person another limit than everyone has, or none; see [Attachments](#attachments).
- **Delete** removes the account for good; see [Deleting a workspace or an account](#deleting-a-workspace-or-an-account).
- **Storage:** how large the database, the files and the backups are, how much room the disk has, and whose it is. What is in a workspace counts for its owner. Below it are the changes Inkpact refused because it could not read them; they do no harm.
- **Backups:** see "What the app does by itself".
- **Security log:** who signed in, what failed, what was shared, by person and by kind.

**The page does not show what people write.** You see the name of a workspace or the title of a page only when you can open it in the app anyway; otherwise it says "a workspace of" its owner. Keep in mind that whoever runs the server can always read its database: the page only makes sure that you do not read along by accident.

## A forgotten password

Someone who knows their password changes it under **Settings → Account**; that signs out their other devices.

For a forgotten one, the server can mail a link once you [set up mail](#mail): **Forgot your password?** on the login page, or **Mail a link for a new password** under **Administration → People**. The link works once, for an hour at most, and signs the person out everywhere when they use it. Someone who asks more than once gets one mail in five minutes, and five a day.

Without mail, or when the administrator's own mail does not work, whoever can run a command in the container can set a new password for any account:

```bash
docker compose exec app dotnet Inkpact.Api.dll reset-password you@example.com
```

It asks for the new password twice, without showing it (12 to 128 characters). On Unraid, open the container's console and run the part from `dotnet`. With a PostgreSQL you already run: `deploy/inkpact.sh reset-password you@example.com`.

- `--generate` makes a random password and prints it once.
- `--password-stdin` reads it from standard input, for a script. The password is never given as an argument, where the shell's history and the process list would keep it.

The account is signed out everywhere, and a login lockout of that address is cleared. A browser that still has a page open stops syncing within five minutes and then asks to sign in. The command needs the app to have started once on this version: it refuses a database with a migration waiting.

## Mail

With a mail server set:

- someone who forgot their password gets a link for a new one, and everyone hears by mail when their password was changed;
- people can have their reminders by mail, under **Settings → Reminders**. It is off until they turn it on. The mail has the title of the page in it, which every mail server on the way can read;
- people can change the address of their account, under **Settings → Account**. A link goes to the new address, and has to be opened by someone who is signed in to that account. The old address hears of it.

Inkpact sends through the mail account you give it; it does not receive mail and is no mail server itself.

| Setting | What |
| --- | --- |
| `App__PublicUrl` | The address people open Inkpact at, such as `https://notes.example.org`, with nothing after it. The links in a mail lead there |
| `Mail__Host` | Your provider's mail server for sending (SMTP), such as `smtp.example.org` |
| `Mail__Port` | `587`, unless your provider says otherwise |
| `Mail__Security` | `starttls`, the default, usually with port 587; `tls`, usually with port 465; or `none` |
| `Mail__Username`, `Mail__Password` | The login of the mail account. Many providers want an *app password* here instead of your own |
| `Mail__From` | Who the mails are from: `inkpact@example.org`, or `Inkpact <inkpact@example.org>`. Your provider has to allow that address |

`App__PublicUrl`, `Mail__Host` and `Mail__From` belong together, and so do the user name and the password: with only some of them the app stops and says which one is missing. In `docker-compose.yml` they are there as comments, with the password in `.env`; in the Unraid template they are under the advanced settings; with a PostgreSQL you already run they are `APP_PUBLIC_URL` and the `MAIL_` lines of `deploy/.env`.

- **The connection is always encrypted,** with a certificate the container trusts, or the mail does not go. A mail server on your own network with a certificate you signed yourself does not work with `starttls` or `tls`. `none` sends everything in the clear, so it is only for such a server that asks for no password.
- **When the mail server is away,** a mail is tried again after 1, 5 and 15 minutes. A restart loses the mails that were waiting; whoever waits for a link asks again.
- **A mail that does not arrive** may be in the spam folder. The domain of `Mail__From` needs the records (SPF, DKIM) your provider tells you about.

**Try it out** with **Send a test mail** on the administrator's page. It goes to your own address, and the page says at once what is wrong if the mail server does not take it.

**When mail does not go out,** the administrator's page says so, and the log has a line such as `Mail password_reset not sent: credentials (the mail server's code: 535)`. It never holds the address.

| In the log | What to look at |
| --- | --- |
| `unreachable`, `timeout` | The host and the port, and whether the container may reach them. Many home connections cannot send on port 25 |
| `no_encryption` | The port and `Mail__Security` do not go together, or the server offers no encryption |
| `certificate` | `Mail__Host` is not the name in the server's certificate, or the container does not trust who signed it |
| `credentials` | The user name or the password; many providers want an app password |
| `sender_refused` | The provider does not send for the address in `Mail__From` |
| `recipient_refused` | The receiver's address does not exist. When it does: the server sends only to its own addresses, or not for the address in `Mail__From`, which some servers say only here |
| `refused` | The mail server refused the login for now, or the mail itself. Its code says more: one in the 400s is for now, and Inkpact tries again |

## Signing in with Authentik, Authelia or Keycloak

If you run an identity provider, people can sign in to Inkpact with it. It has to speak OpenID Connect, as these three do. Without the settings below there is no button and nothing changes.

**1. Make a client at the provider,** with this redirect address, exactly:

```
https://<your Inkpact address>/api/auth/oidc/callback
```

- **Authentik:** Applications → Create with provider, type OAuth2/OpenID. Choose the client type *Confidential*, the redirect address as *Strict*, and a **signing key**: without one Authentik signs with the client secret, and Inkpact refuses that. The address for the setting below is `https://<authentik>/application/o/<slug>/`, with the slug of the application.
- **Authelia:** a client under `identity_providers.oidc.clients`. The address for the setting below is Authelia's own, `https://<authelia>`. Inkpact gets the plain secret, and Authelia's configuration its hash:

  ```yaml
  - client_id: inkpact
    client_name: Inkpact
    client_secret: '$pbkdf2-sha512$...' # the hash
    redirect_uris:
      - https://<your Inkpact address>/api/auth/oidc/callback
    scopes: [openid]
    token_endpoint_auth_method: client_secret_post # needed: Inkpact sends the secret this way
    authorization_policy: two_factor
  ```

- **Keycloak:** Clients → Create client, type OpenID Connect, with *Client authentication* on and *Standard flow* as the only flow. The secret is on the client's Credentials tab. The address for the setting below is `https://<keycloak>/realms/<realm>`.

Inkpact asks for the scope `openid` only: it wants to know who someone is, not their name or address.

**2. Set these on the container,** and restart it:

| Setting | What |
| --- | --- |
| `Oidc__Authority` | The provider's address, as above. It must be `https://` |
| `Oidc__ClientId`, `Oidc__ClientSecret` | The client you made |
| `Oidc__Name` | Optional, what the button says: `Authentik` makes it "Continue with Authentik" |

In `docker-compose.yml` they are there as comments, with the secret in `.env`; in the Unraid template they are under the advanced settings; with a PostgreSQL you already run they are the `OIDC_` lines of `deploy/.env`. With only some of the first three set, the app stops and says which one is missing.

**The container must reach the provider at the same address as your browser,** with a certificate it trusts (one from Let's Encrypt is fine, one you signed yourself is not).

**3. Link your account,** once: sign in with your password, go to **Settings → Account → Signing in with …**, and choose **Link with …**. From then on the button on the login page signs you in. Everyone who has an account does this for themselves. Inkpact never links by email address, as whoever can choose their address at the provider could then take over someone's account.

**Someone new** still needs an invite: being known to your provider is not enough. On the invite's page they can continue with the provider instead of choosing a password.

### Turning passwords off

As long as passwords work, someone who has yours gets past the two-factor of your provider. With `Auth__PasswordLogin` on `'false'` the provider is the only way in.

- **Link the administrator's account first.** While it is not linked, the app writes a warning to its log at every start.
- **The way back is the setting:** put it on `'true'` and restart, and passwords work again. Someone who joined with the button never had one: they get one with a link by mail or with `reset-password` (see "A forgotten password").
- People who are signed in stay signed in.

### Good to know

- **Someone you remove at the provider stays signed in to Inkpact,** for up to 30 days after they last used it, and a password they have here keeps working. **Block** them on the administrator's page as well: that ends their sessions at once and keeps them out, whichever way they try.
- **Another issuer means that everyone links again.** Inkpact knows a person by the provider's address and their id there. Another provider, another domain, or in Authentik another slug for the application, makes them someone new. If you can, turn passwords on before such a change. Whoever has no password first needs one (see "A forgotten password"); then they sign in and link.
- **Signing out of Inkpact** does not sign you out at the provider.

**When the button does not work,** the log has a line with the reason:

| In the log | What to look at |
| --- | --- |
| `provider_unreachable`, `provider_timeout` | The container cannot reach the provider at that address, or does not trust its certificate |
| `provider_error invalid_client`, or with Keycloak `provider_error invalid_request` | The client ID or secret is wrong, or Authelia's client has no `client_secret_post` |
| Anything that starts with `signature_` | In Authentik, no signing key is chosen |
| `issuer_invalid` | `Oidc__Authority` is not the address the provider gives itself |
| `token_expired_or_clock_wrong` | The clocks of the two servers differ |
| `browser_unknown` | The proxy does not say that the browser uses HTTPS (see "Behind a reverse proxy"), or the browser blocks cookies |

An error that the provider shows on its own page, before you come back, is nearly always the redirect address.

## Version history

Inkpact keeps earlier versions of every page: a few minutes after a page stops changing (at the latest five minutes into
a long edit), and at every rename. Open a page's history from the clock in its header, look at a version, and restore it.
A restore puts back the content and the title, and keeps the page as it was in a version of its own for at least a day,
so a restore can be undone the same way. The page's place, tags, favorites and to-do settings are not touched.

Each version made from this release on also records whose edits it holds, and the history names them; versions from before
it never get names. **Show changes** marks what was added and removed since the version before.

Between the versions the history lists who changed the page outside its text: ticked it or gave it a due date, tagged it, moved
it, or put it in the trash. That is kept for as long as the last window below, also starts with this release, and stops while
history is off.

**History is not a backup.** It lives in the same database as the pages: a lost database or volume takes it along. Keep
the backups described above.

The owner of the workspace sets how much is kept under **Settings → History** (in the account menu); everyone else can read it.

- **Every version** for the first hours (24 by default), **then the newest of each day** until a number of days (30),
  **then the newest of each week** until a number of days (365). Older versions are removed, within the hour.
- **A size limit** (off by default) counts the versions' content, including the text of notes kept as files, and not
  pictures, files or what Postgres adds. When it is reached, the oldest versions go first, also ones younger than the
  windows above; the page before a restore is protected for its day.
- **Turning history off** keeps no new versions; the versions there are stay and are thinned as before. Restoring needs
  history on, as it keeps the page as it was.
- Shortening a window or lowering the limit asks first: the versions that no longer fit are removed, and raising the
  numbers later does not bring them back.

After an upgrade from a version without history, existing pages get their first version in the background, oldest change
first: about two hours per 5,000 pages, without slowing editing down.

## The trash

A page you delete goes to the trash with everything below it, and can be restored from there. **After 30 days it is deleted for good,** with its history and what was shared of it; its files go [a while later](#attachments). The app looks once a day, and first 10 minutes after it starts.

- **Sooner:** the owner of the workspace can delete a page in the trash for good (**Delete now**), or empty the trash. Both ask first, and say how many pages go. Nobody else can, and nothing undoes it, except a [dump](#what-you-delete-for-good-is-in-the-dumps-a-little-longer) from before.
- **Someone who has the page open** is told that it was deleted. What they typed without a connection is not lost: it stays on their device, where they can copy it, until they remove it there.
- **Setting:** `Trash__RetentionDays` (`30`) is the number of days, for the whole server. `0` keeps everything until someone deletes it.
- **After the update to the version that brings this,** what is in the trash gets its full 30 days from that moment, however long it was there. To keep it all, set `0` before you update.
- **Importing from Joplin again** does not bring back what you deleted for good, unless you ask for it on the import page.

## Attachments

A file added to a page is stored once per content (by its SHA-256), however often it is added, under `/data/attachments`. One file may be 50 MB; set `Attachments__MaxFileSize` (in bytes) in the compose file's `environment` to change that. To keep attachments on another disk, mount a second volume at `/data/attachments`, writable by UID 1654. If you change the limit and run behind a proxy, check that the proxy allows request bodies of that size too.

**A file that no page has any more is removed after 30 days,** so emptying the trash makes room about a month later. **Administration → Storage** says how much, and when. A page in the trash still has its files. The app looks once a day, and first 20 minutes after it starts.

- **A picture that you took out of a page** goes as well: 30 days after no page shows it any more, and not while a version of the page still has it. Then the file has 30 days of its own, so the room comes back about two months later, or once the last version that has it is gone. The same holds for a file that was uploaded and never got into a page's text.
- **Setting:** `Attachments__KeepUnusedDays` (`30`) is the number of days, for both; `0` keeps every file for good.
- **A dump keeps files too:** one of the daily dumps, or one made with **Back up now**, that is older than the moment a file became unused keeps it. The daily ones are gone after a week, but a dump you once made by hand can hold files for as long as it is there. Remove it when you want the room back.
- **Leftovers** of uploads that were cut off are found as well. The app only ever removes files that it named itself, so anything else in the folder stays.

**A limit on what one person's files take:** set `Storage__QuotaPerPerson` to a number of bytes (10 GB is `10737418240`). Without it, or with `0`, there is no limit. Under **Administration → People** you give one person another limit, or none, and **Storage** there shows what everyone uses of theirs. Everyone sees their own under **Settings → Your account**.

- **What counts** is every file in the workspaces that someone owns, whoever added it, with the trash, and each file once. Text and version history do not count.
- **At the limit** a new file is refused, and nothing else: everyone can go on writing, and nothing is ever removed. Deleting pages for good makes room at once.
- **An import** has to fit as a whole. If it does not, nothing is imported, and the page says how much room is missing.

## Exporting everything

**Settings → Workspace → Export everything** downloads a zip of every note you can read in the workspace, as Markdown files, with their pictures and files. It needs no Inkpact to read: open it in a text editor, Obsidian, or any tool that reads Markdown folders. A note is `Title.md` and the notes under it are in a folder with the same name beside it; pictures and files are in `_attachments`; links between notes are relative paths; and the title, dates, tags and to-do state of each note are at the top of its file. The `README.md` inside says the same.

One person makes one export at a time, and the server makes three at the same time; `Export__MaxAtOnce` changes that number.

This is a copy you can read, **not a replacement for the backup** above: it leaves out the trash, the edit history and accounts, and a note's tags and to-do state are text in its file, not something you can restore from it. Take one now and then, so that your notes are never only in a form that needs Inkpact.

The zip is made while it downloads, so a large library takes a minute and nothing is kept on the server. If the download stops half way it shows as failed in the browser; start it again. A reverse proxy that holds a response back until it is complete, or ends it after a time, needs to let this one through (for Traefik, the default is fine).

## Importing from Joplin

In Joplin desktop, choose File → Export all → JEX (leave encryption off; an encrypted note cannot be imported, and the report lists it). Then open **Settings → Workspace → Import from Joplin** in Inkpact and pick the file.

- **Where the file waits:** the upload is written to `/data/imports` until the import has read it, and deleted when the import ends. Make room for it: it is as large as your export, resources included. A file left by a restart is removed at the next start.
- **How large it may be:** 2 GB. Set `Import__MaxFileSize` (in bytes) in the compose file's `environment` to change it. Behind a reverse proxy, check that the proxy allows request bodies of that size and does not cut a slow upload short (nginx: `client_max_body_size` and `proxy_request_buffering off`).
- **Very long notes:** a page is opened by sending its whole state in one go, so a note is only turned into text up to a limit. A note whose text is over 8,000,000 bytes (`Import__MaxNoteTextBytes`), or whose page would be over 8 MiB (`Import__MaxNoteUpdateBytes`), becomes a page that holds the note as a file (`.md` or `.html`) to download, with the pictures and files it uses; the report says so. When a large note changes in Joplin, the import compacts its page right after replacing the content, so only the new text has to fit; the old and new content together must be within three quarters of `Sync__MaxQueuedBytes` (12 MiB by default), or the note becomes a file. The page of a note is about a fifth larger than its text, so this holds for a note of up to about 5 MB of text; one of 6 MB becomes a file when it changes. If the compaction cannot run at that moment, the background compaction does it later (usually within half a minute). A note over 50 MB cannot be kept and is skipped. Raise these two only together with `Sync__MaxQueuedBytes` (16 MiB by default), which must be at least twice as large as either: the server refuses to start otherwise. A page of over 5 MiB still opens and can be edited, with a notice that it may be slow. Editing stops a page at three quarters of `Sync__MaxQueuedBytes` (12 MiB by default): the server refuses a change that would make it larger, though deleting text still works, so the page can always be opened. When a change from elsewhere removes what you typed offline in a page, the app keeps it in a copy of the page, which may be a page's limit and an eighth more: 9 MiB by default, which raising `Sync__MaxQueuedBytes` raises too. That copy is sent in one request of about 13 MB (the content in base64), to `POST /api/workspaces/{id}/pages`. **A reverse proxy must let requests of that size through on every route, not only on the import:** nginx's default `client_max_body_size` is 1 MB, which would refuse the copy of any page over about 700 KB; set it to at least `20m` (Traefik and Caddy set no limit unless you add one).
- **One at a time:** a workspace takes one import at a time, and the server runs imports one after the other.
- **If the app stops during an import,** the import is marked as interrupted when it starts again. Upload the same file again: what was already imported is skipped, the rest is added.
- **Importing the same file twice** adds nothing; the report says every item was already imported.

### Importing again

While you use Joplin and Inkpact side by side, export again and import the new file. Nothing is duplicated: every note, notebook and tag is recognised by its Joplin id.

- **Changed only in Joplin:** taken over. That is a note's text (also on a page someone has open), title, notebook, tags, to-do state, completion and due date, a notebook's title and place, and a tag's name.
- **Changed only in Inkpact:** left alone, and not reported.
- **Changed in both:** what you changed in Inkpact stays. For the text of a note, Joplin's version becomes a new page right after it, titled with " (Joplin)" added. For a title, notebook, tag name or to-do field, the value in Inkpact stays and the report says so once.
- **Deleted in Joplin:** a note or notebook that is in Joplin's trash goes to the trash in Inkpact too, where you can restore it, unless you changed it here. A note that is missing from the export is never deleted: an export can be of one notebook. A page that the import put in the trash is not restored when you restore the note in Joplin; restore it in Inkpact.
- **Deleted in Inkpact for good:** stays away, also when it is still in Joplin; the report counts it. The same goes for new notes in a notebook that you deleted here. To have them back, tick **Also bring back notes that were deleted here** on the import page before you choose the file: they come as new pages, so links to them in pages that are already here stay broken.
- **Links between notes** become links to the pages, also to a note that you import later.
- **The first import after an update of the converter** converts the pages you did not change again, so a better conversion reaches notes that are already imported. A page you changed keeps its content.

## Search

The search box (run 1.17) finds a page by its title, its tags and its text, in the current workspace. Capitals and accents do not matter (`cafe` finds `Café`), and a word that is only half typed already finds its page (`vergad` finds `vergadering`), in English and Dutch alike: words are not reduced to their stems. A page in the trash, or under one, is not found.

- **When a word becomes findable:** a title or a tag at once; the text of a page after the page has been compacted, which is when it has had two minutes without an edit (`Compaction__IdleAfter`, `00:02:00` by default) or 500 edits.
- **How much of a page is searched:** the first 200,000 characters of its text, about 100 printed pages. A word further on is not found. A note that the import keeps as a file (a very long note) is found by its words like any other page: the import keeps its text for search in a column of its own, and a note imported as a file before that was added gets its text at the next import from Joplin, which converts it again (only when you did not change its page here). The words stay findable if you delete the file from the page by hand.
- **Words joined by punctuation** are found one by one: `pdf` finds `report.pdf`, `example` finds `user@example.com`, `11` finds `2026-11-03`.
- **The first start after an update that changes the search columns** (the update that brought search, and the one that searches notes kept as files) builds them again for every page, which rewrites the pages table once each time: with tens of thousands of long notes, it can take a minute or two before the app answers.
- **The extension:** PostgreSQL's `unaccent` (part of every official image). The migration creates it, which the owner of the database may do; a database owned by another role needs `CREATE EXTENSION unaccent` run once by a superuser before the app starts.

## Updating

```bash
docker compose pull
docker compose up -d
```

**Which image:** the compose file runs `ghcr.io/gotgeeks/inkpact:latest`, the newest release. Each release is also tagged with its version (`0.1.0`) and its minor version (`0.1`); set `INKPACT_IMAGE` to stay on one. The release notes are on [GitHub](https://github.com/GotGeeks/Inkpact/releases); read them before updating while Inkpact is at 0.x. `edge` is every change merged to `main`, for a test instance; it is checked the same way but has had no use yet.

A release's image can be rebuilt with the operating system's security fixes. It is the same version with the same code, and `latest`, the version and the minor version tags move to the new image, so `docker compose pull` picks it up. An image pinned by its digest (`@sha256:...`) never changes.

A release's images are published a while after the release itself appears, once they have passed their checks: if `pull` finds nothing new, try again in half an hour.

When the new version changes the database, the app writes a `pg_dump` to `/data/backups` first and stops with a clear message if that fails, before it changes anything. Old dumps are not removed; see "The dumps before a migration" for removing them.

**Which version runs:** **Settings → About** says so, for everyone signed in.

**The update notice:** once a day the app asks GitHub for Inkpact's newest release. When it is newer than the running version, the administrator sees it under Settings in the account menu, and **Settings → About** links to its release notes.

- **What is sent:** one request to `api.github.com` for the public release list, which names the app and its version. Nothing about your install, your users or your notes. The browser never contacts GitHub itself.
- **Turning it off:** set `UpdateCheck__Enabled` to `false` (it is in the compose file, commented out). A build without a version (see "Building the image yourself") never asks.

## Verifying the image

Every published image (each release, and `edge`) is signed with [cosign](https://docs.sigstore.dev/) by the workflow that built it, without a key: the signature names that workflow. To check an image before you run it, with cosign 3 or later (cosign 2 does not find these signatures and says "no signatures found"):

```bash
cosign verify ghcr.io/gotgeeks/inkpact:0.1.0 \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity https://github.com/GotGeeks/Inkpact/.github/workflows/image.yml@refs/heads/main
```

Each image also carries its SBOM (every package in it) and its build provenance (which commit and workflow made it):

```bash
docker buildx imagetools inspect ghcr.io/gotgeeks/inkpact:0.1.0 --format '{{ json .SBOM }}'
docker buildx imagetools inspect ghcr.io/gotgeeks/inkpact:0.1.0 --format '{{ json .Provenance }}'
```

## Behind a reverse proxy

The proxy must terminate HTTPS and send `X-Forwarded-Proto`, (Traefik sends `wss` for the sync WebSocket, which the app reads as `https`) and must pass the `Host` header through unchanged (the sync WebSocket checks that the `Origin` matches). The app trusts forwarded headers from the private ranges (10/8, 172.16/12, 192.168/16), which covers Docker and Unraid. For a proxy outside those, uncomment `Network__TrustedProxies__0` in the compose file. The app expects one proxy in front of it. With two (a Cloudflare or Tailscale tunnel in front of Traefik, for example), set `Network__ForwardLimit` to `2`: otherwise every visitor appears to come from the outer proxy and they share one login limit (ten attempts a minute). The inner proxy has to pass on what the outer one says: Traefik only does that for a proxy it trusts (see the example). WebSockets need no extra proxy setting.

The app sets its own security headers, including a strict Content-Security-Policy. Add only HSTS in the proxy.

The app also sends its scripts and stylesheets compressed (Brotli, or gzip over plain HTTP), so the proxy does not have to. It compresses the list of pages as well, and no other answer. Leave compression off for `/api` in the proxy: the answers hold what several people wrote, and the size of a compressed answer can give some of that away to someone who watches the connection. For the list of pages that is an [accepted risk](threat-model.md#accepted-risks).

### Traefik example

With Traefik in the same Docker network, remove the `ports` section from `app` and add labels (names to match your setup):

```yaml
    labels:
      - traefik.enable=true
      - traefik.http.routers.inkpact.rule=Host(`inkpact.example.com`)
      - traefik.http.routers.inkpact.entrypoints=websecure
      - traefik.http.routers.inkpact.tls.certresolver=letsencrypt
      - traefik.http.services.inkpact.loadbalancer.server.port=8080
    networks:
      - default
      - traefik
```

with the `traefik` network declared as external at the bottom of the file.

Two settings belong in Traefik's own configuration, on the entry point for HTTPS:

```yaml
entryPoints:
  websecure:
    address: ':443'
    transport:
      respondingTimeouts:
        readTimeout: 30m # large uploads
    forwardedHeaders:
      trustedIPs: ['192.0.2.10'] # only with a second proxy in front of Traefik: its address
```

- **`readTimeout`:** Traefik 3 cuts off every request that takes longer than 60 seconds to arrive. A large file or a Joplin export over a slow connection then fails halfway.
- **`trustedIPs`:** without it Traefik drops the visitor's address that the outer proxy passes on, and `Network__ForwardLimit` changes nothing. List only the outer proxy, not a whole Docker network: whoever is in this list can claim any address.

## Unraid

**With the template** (Inkpact alone, against a PostgreSQL container):

1. **PostgreSQL 18:** if Unraid does not run one yet, add the official `postgres` container from Community Apps, with the tag `18` (or `18-alpine`). In its console (`psql -U postgres`), make the user and the database once: `CREATE ROLE inkpact LOGIN PASSWORD '...'; CREATE DATABASE inkpact OWNER inkpact;`.
2. **The data folder,** in the Unraid terminal, once: `mkdir -p /mnt/user/appdata/inkpact && chown -R 1654:1654 /mnt/user/appdata/inkpact`. A folder Unraid makes by itself belongs to root, and the app (which runs as UID 1654) then stops at once with a line in its log saying to run this.
3. **The template:** Docker → Add Container → Template, with the URL `https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/unraid/inkpact.xml`. (Inkpact is not listed in Community Apps until its first public release.) Fill in:
   - **Database connection:** the server's address (the Unraid server's own, not `localhost`), and the password. With both containers on one custom Docker network, the PostgreSQL container's name works too.
   - **Setup code:** one of your choice.
4. **Apply,** open the web UI, and create the administrator with the setup code.

The template runs the image as the compose file does: a read-only root filesystem, no extra privileges, and `/data` on the appdata folder. The Docker tab shows whether it is healthy (`/api/health/ready`). **To update,** use Unraid's **Check for updates**, then **Apply update**: the template follows `latest`. A daily backup of the appdata folder to another disk is a whole backup: Inkpact keeps dumps of its database in it (see "Backup and restore").

**With a stack** (the Docker Compose Manager plugin): add a stack, paste the compose file and the `.env`, and point the volumes at `/mnt/user/appdata/inkpact/...` if you prefer bind mounts (the folder for `/data` must be writable by UID 1654). To run Inkpact alone against a PostgreSQL server you have, from a checkout of this repository, use the next section.

## With a PostgreSQL you already run

`deploy/docker-compose.external-db.yml` runs the app alone against a PostgreSQL server you have (on Unraid, a NAS, another host), with an image built from a checkout of this repository, so a change on `main` is running as soon as it is built. `deploy/inkpact.sh` does the work; it needs bash, git, Docker with BuildKit and Docker Compose (on Unraid: the Docker Compose Manager plugin).

1. **Settings:** copy `deploy/external-db.env.example` to `deploy/.env` and fill it in: where Postgres is (`DB_HOST`, the host's LAN address from a container, not `localhost`; or the Postgres container's name with `INKPACT_NETWORK` set to its network), the user and database to use, the port, and where the app's files go (`INKPACT_DATA`, for example `/mnt/user/appdata/inkpact`).
2. **`deploy/inkpact.sh init`:** makes the data folder and gives it to UID 1654. With `PG_CONTAINER` set (the Postgres container's name), it also creates the user and the database in it, and says so when the server is not PostgreSQL 18. Without it, create them yourself: `CREATE ROLE inkpact LOGIN PASSWORD '...'; CREATE DATABASE inkpact OWNER inkpact;`.
3. **`deploy/inkpact.sh build`**, then **`deploy/inkpact.sh up`**. The first build takes a few minutes; later ones reuse its layers.
4. **`deploy/inkpact.sh setup-code`** shows the code for creating the administrator. Open `http://<host>:<INKPACT_PORT>` and create it.

Afterwards, **`deploy/inkpact.sh update`** pulls `main` and runs `up`, which builds what changed (every `up` does, `pull_policy: build`) and restarts the app. A migration writes a dump to the data folder's `backups` first. `status`, `logs` and `down` do what they say; `down` leaves the database and the data folder alone. `backup`, `restore` and `reset-password` are described under "Backup and restore" and "A forgotten password". To go back to an earlier version, check out that commit and run `up` (a database that a newer version migrated stays migrated: restore its dump for that).

**Unraid, with the Docker Compose Manager plugin** (no script):

1. Once, in the terminal: the data folder (`mkdir -p /mnt/user/appdata/inkpact && chown -R 1654:1654 /mnt/user/appdata/inkpact`), and the user and database in your Postgres container (`docker exec -it <postgres container> psql -U postgres`, then the two statements above).
2. **Docker → Add New Stack**, name it `inkpact`. Edit its compose file: paste `deploy/docker-compose.external-db.yml`. Edit its env file: paste `deploy/external-db.env.example` and fill it in, with `INKPACT_SOURCE` set to your checkout (for example `/mnt/user/appdata/inkpact-src`) or to `https://github.com/GotGeeks/Inkpact.git#main`, which needs no checkout.
3. **Compose Up** builds the image (a few minutes the first time) and starts the app. The first-run setup code is in the stack's log.
4. **To update:** with a checkout, `git pull` in it first; then **Compose Up** again. With the GitHub address, Compose Up alone builds the newest `main`. Only what changed is built again.

To join the network your Postgres container is on (and use its name as `DB_HOST`), add this to the stack's compose file:

```yaml
networks:
  default:
    name: proxynet # the Postgres container's network
    external: true
```

**PostgreSQL:** Inkpact makes its own tables and one extension that ships with PostgreSQL (`unaccent`, for search; see "Search"). It is tested on PostgreSQL 18. An older server and PostgreSQL 19 should work, but the tests do not run on them; one newer than 19 cannot be backed up by the image's `pg_dump` 19 before a migration, and the app then does not start. If the app cannot connect, check that the server accepts connections from the container's address (`pg_hba.conf`), or put both containers on one network with `INKPACT_NETWORK`. A password with a `;` in it does not fit the connection string: choose another.

## Building the image yourself

```bash
docker build -t inkpact .
INKPACT_IMAGE=inkpact docker compose up -d
```

Such an image says it is a development build (`0.0.0-dev`) and never looks for updates. To give it a version, build it with `--build-arg INKPACT_VERSION=0.1.0`, which is what the published images are built with.
