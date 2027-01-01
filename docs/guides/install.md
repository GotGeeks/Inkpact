# Install Inkpact

You need a computer that stays on and has Docker. In about ten minutes you have a server of your own, with an account to sign in with.

> [!TIP]
> Only want to look around? [The demo](demo.md) has made-up notes and nothing to set up. On Unraid, follow [Inkpact on Unraid](unraid.md) instead: it uses Unraid's own screens. If you already run PostgreSQL and want to use that, see [With a PostgreSQL you already run](own-postgresql.md).

## What you need

- **Docker with Docker Compose.** `docker compose version` has to print a version. If it does not, follow [Docker's own instructions](https://docs.docker.com/engine/install/).
- **A 64-bit processor,** Intel or AMD (amd64) or ARM (arm64), such as a Raspberry Pi 4 or 5 with a 64-bit system.
- **Room for your notes and files,** on a disk that you back up.

Inkpact runs as two containers: the app, and the PostgreSQL database that holds the notes.

## 1. Get the two files

Make a folder and download the compose file and an example of the settings:

```bash
mkdir inkpact && cd inkpact
curl -fLO https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/docker-compose.yml
curl -fL https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/.env.example -o .env
```

## 2. Choose the two secrets

Open `.env` in an editor and fill in the two empty lines:

| Setting | What it is |
| --- | --- |
| `POSTGRES_PASSWORD` | The password between the app and its database. You never type it again |
| `AUTH_SETUP_CODE` | A code that you type once, to create the first account |

Both can be any long random text of letters and digits. This makes them for you:

```bash
sed -i "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$(openssl rand -hex 24)|" .env
sed -i "s|^AUTH_SETUP_CODE=.*|AUTH_SETUP_CODE=$(openssl rand -hex 8)|" .env
grep AUTH_SETUP_CODE= .env   # the code for step 4
```

> [!IMPORTANT]
> Choose the database password before the first start. The database takes it over then, and changing it in `.env` later does not change it there.

## 3. Start it

```bash
docker compose up -d
```

The first time, Docker downloads the images. `docker compose ps` shows both containers as `healthy` when Inkpact is ready, usually within a minute.

## 4. Create your account

Open `http://<address of the server>:8080` in a browser. Fill in the setup code from `.env`, your name, your email address and a password, and choose **Create account**.

![The setup page: setup code, name, email, password and the name of the first workspace](../screenshots/desktop-setup.webp)

This first account is the administrator. The setup page closes for good once it exists, and the code does nothing any more. Leave its line in `.env`, though: the compose file does not start without it.

## What next

- **[First steps](first-steps.md)** shows you around.
- **[HTTPS](https.md)** is needed to install Inkpact on your phone, to read pages offline and to get reminders. Do this before you reach Inkpact from outside your home.
- **[Backups](backup.md):** Inkpact keeps a daily copy of its database, but on the same disk. Copy it somewhere else as well.
- **[All settings](settings.md)** lists what you can change.

Something not working? See [Troubleshooting](troubleshooting.md).
