# Troubleshooting

Start with the log and the state of the containers. Most problems say there what they are:

```bash
docker compose ps
docker compose logs --tail 50 app
```

## Starting

| What you see | What to do |
| --- | --- |
| `Set POSTGRES_PASSWORD in .env`, `Set AUTH_SETUP_CODE in .env` | Fill in both lines in `.env`, next to `docker-compose.yml`. `AUTH_SETUP_CODE` stays there, also after the first account |
| `password authentication failed` | The database took over the password at its first start. Put the old one back in `.env`. On a new server without notes, `docker compose down -v` starts over: **this deletes everything** |
| A line about user 1654 and `chown` | The data folder belongs to root. Run the command in that line |
| `port is already allocated` | Something else uses port 8080. Set `INKPACT_PORT=8090` in `.env` |
| It stops and names a setting | One of a group is missing, such as `Mail__From` with `Mail__Host`. The line says which one |
| It takes minutes after an update | It makes a copy of the database and changes it. Do not stop it. The log says when it is done |

## Signing in

| What you see | What to do |
| --- | --- |
| The setup page does not take the code | Use the one from `AUTH_SETUP_CODE`. Without that setting, look in the log for `FIRST-RUN SETUP` |
| You forgot your password | See [A forgotten password](administration.md#a-forgotten-password) |
| Too many attempts | Wait a few minutes. If this happens to everyone at once, Inkpact sees your proxy as the visitor: see [Tell Inkpact about the proxy](https.md#tell-inkpact-about-the-proxy) |
| Single sign-on gives an error | See [When it does not work](single-sign-on.md#when-it-does-not-work) |

## Writing

| What you see | What to do |
| --- | --- |
| The label stays at **Connecting…** | The live connection does not get through. In the proxy, allow WebSockets, pass on the `Host` header and send `X-Forwarded-Proto`. See [HTTPS](https.md) |
| It works at home, and not from outside | You use another address or proxy there. Check that one |
| A file is too large | One file may be 50 MB: [Limits](storage.md#limits). If a smaller one fails too, the proxy stops it: nginx allows 1 MB until you set `client_max_body_size` |
| Search does not find new text | It follows about two minutes after the last change. If it stays away, look whether **Administration** says that the part that reads pages is not running |

## On your phone

| What you see | What to do |
| --- | --- |
| No choice to install it | Use `https://`. On an iPhone, use Safari |
| "Only a page previously opened and saved on this browser can be reopened offline" | Open the pages you need once with a connection: [Without a connection](offline.md#without-a-connection) |
| No reminders | See [When no reminder comes](todos.md#when-no-reminder-comes) |
| An old version stays | Close all tabs and windows of Inkpact, and open it again |

## Backups

**Administration → Backups** says when one failed. The log has the reason:

| In the log | What to do |
| --- | --- |
| `the disk has ... bytes free` | Make room, or keep fewer with `Backup__Keep` |
| `the folder of the dumps cannot be used` | The folder has to belong to user 1654: `chown -R 1654:1654 <folder>` |
| `dump_failed` | The database was away, the disk was full, or PostgreSQL is newer than 19. This shows what the program itself says: `docker compose exec app pg_dump -h postgres -U inkpact -d inkpact -f /dev/null` |

## Ask for help

A question about how something works or how to install it? [Ask it in the discussions](https://github.com/GotGeeks/Inkpact/discussions). Is something broken? Open [an issue on GitHub](https://github.com/GotGeeks/Inkpact/issues/new/choose) with:

1. what you did, what you expected and what happened;
2. the version, from **Settings → About**;
3. how you run it (Docker Compose, Unraid, your own PostgreSQL), and which proxy you use;
4. the lines from the log around that moment. They have no text or titles of your notes in them.

Found a hole in the security? Please [report it privately](../../.github/SECURITY.md) instead.
