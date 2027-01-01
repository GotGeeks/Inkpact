# All settings

Everything you can set on the server, with what it is when you leave it alone. Inkpact runs fine without any of these.

## How to set one

**With `docker-compose.yml`,** add a line under `environment` of `app`, or remove the `#` in front of the one that is there already. Then run `docker compose up -d`:

```yaml
    environment:
      Trash__RetentionDays: 90
      Backup__Daily: 'false'
```

The two underscores belong to the name. Put `true` and `false` in quotes. Keep passwords in `.env`, as the examples in the file do.

**On Unraid,** the settings are in the template, under the advanced ones. For one that is not there, add a variable with the name from this page.

**With a [PostgreSQL you already run](own-postgresql.md),** the most common ones have a name of their own in `deploy/.env`, such as `TRASH_RETENTION_DAYS`. That file explains each of them.

> [!NOTE]
> A few settings are in the app itself, under **Settings** and **Administration**: how long versions are kept, who may do what, and a limit on one person's files.

## Starting up

| Setting | Default | What it does |
| --- | --- | --- |
| `ConnectionStrings__Inkpact` | | Where the database is, and how to sign in to it |
| `Auth__SetupCode` | a random one, in the log | The code for creating the first account. It does nothing after that |

## Reaching it

See [HTTPS and a reverse proxy](https.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `App__PublicUrl` | | The address people open Inkpact at, such as `https://notes.example.org`. Needed for mail: the links in it lead there |
| `Network__TrustedProxies__0`, `__1` and so on | private addresses | The addresses of your proxies, when they are not in your own network |
| `Network__ForwardLimit` | `1` | How many proxies stand in front of Inkpact |

## Signing in

See [Single sign-on](single-sign-on.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `Oidc__Authority` | | The address of your identity provider |
| `Oidc__ClientId`, `Oidc__ClientSecret` | | The client you made for Inkpact there |
| `Oidc__Name` | | What the button says after "Continue with" |
| `Auth__PasswordLogin` | `true` | `false` leaves the identity provider as the only way in |

## Mail and reminders

See [Mail](mail.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `Mail__Host` | | The mail server that Inkpact sends through |
| `Mail__Port` | `587` | Its port |
| `Mail__Security` | `starttls` | How the connection is encrypted: `starttls`, `tls` or `none` |
| `Mail__Username`, `Mail__Password` | | The login of the mail account |
| `Mail__From` | | Who the mails are from |
| `Push__Subject` | the address that was used | How the push services of browsers can reach you: a `mailto:` or `https://` address |
| `Push__AllowedHosts__0`, `__1` and so on | those of Chrome, Edge, Firefox and Safari | The push services that Inkpact may send to. Your list replaces the default one |

## Files, trash and limits

See [Storage](storage.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `Attachments__MaxFileSize` | `52428800` (50 MB) | The largest file that can be added, in bytes |
| `Attachments__KeepUnusedDays` | `30` | How many days a file stays after the last page that had it is gone. `0` keeps all files |
| `Trash__RetentionDays` | `30` | How many days a page stays in the trash. `0` keeps it until someone deletes it |
| `Storage__QuotaPerPerson` | `0` | How many bytes of files one person may have. `0` is no limit; 10 GB is `10737418240` |
| `Export__MaxAtOnce` | `3` | How many exports the server makes at the same time |
| `Import__MaxFileSize` | `2147483648` (2 GB) | The largest file from Joplin, in bytes |

## Backups and updates

See [Backup and restore](backup.md) and [Updating](updating.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `Backup__Daily` | `true` | Makes a copy of the database every day |
| `Backup__Keep` | `7` | How many of those stay. `0` keeps them all |
| `Database__BackupOnMigrate` | `true` | Makes a copy before an update changes the database. Leave this on |
| `UpdateCheck__Enabled` | `true` | Asks GitHub once a day whether there is a new release |

## The demo

See [Try it first](demo.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `Demo__Enabled` | `false` | The sign-in page offers the accounts of the demo, and every page says that it is one. Leave this off on a server with your own notes |

## Logs and numbers

See [Monitoring](monitoring.md).

| Setting | Default | What it does |
| --- | --- | --- |
| `Logging__Console__FormatterName` | `simple` | `json` writes each line of the log as JSON, for a program that collects logs |
| `Audit__RetentionDays` | `365` | How many days the security log keeps. `0` keeps everything |
| `Metrics__Token` | | Turns on `/metrics` for Prometheus, for whoever sends this token |

## Very long notes

You only need these when an import from Joplin turned a long note into a file and you want it as a page. A page that is this long is slow to open.

| Setting | Default | What it does |
| --- | --- | --- |
| `Import__MaxNoteTextBytes` | `8000000` | The most text in one note that becomes a page |
| `Import__MaxNoteUpdateBytes` | `8388608` (8 MB) | The largest page that an import makes |
| `Sync__MaxQueuedBytes` | `16777216` (16 MB) | Editing a page stops at three quarters of this |

`Sync__MaxQueuedBytes` has to be at least twice each of the other two. Inkpact does not start otherwise. A proxy has to let requests of that size through as well.

## Where things are stored

The image puts these under `/data`. Change them only when you run Inkpact without it.

| Setting | In the image | What is there |
| --- | --- | --- |
| `Attachments__Directory` | `/data/attachments` | The files that people add |
| `Database__BackupDirectory` | `/data/backups` | The copies of the database |
| `DataProtection__KeysDirectory` | `/data/keys` | The keys that keep people signed in after a restart |
| `Import__Directory` | `/data/imports` | A file from Joplin, while it is being imported |
