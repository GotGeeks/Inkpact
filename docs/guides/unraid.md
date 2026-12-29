# Inkpact on Unraid

Inkpact runs as one container next to a PostgreSQL container. You set both up in Unraid's own screens, with a few commands in between.

> [!NOTE]
> Inkpact is not in Community Apps yet: that comes with its first public release. Until then you add it with the address of its template, as below.

## 1. PostgreSQL

If Unraid runs PostgreSQL 18 already, use that one. Otherwise install the official `postgres` container from the Apps tab and give it the tag `18` or `18-alpine`.

Open the console of the PostgreSQL container and start its command line:

```bash
psql -U postgres
```

Make a user and a database for Inkpact. Choose a long password of letters and digits (a `;` or a quote does not work):

```sql
CREATE ROLE inkpact LOGIN PASSWORD 'choose-a-long-password';
CREATE DATABASE inkpact OWNER inkpact;
```

Type `\q` to leave.

## 2. The data folder

Open the Unraid terminal and make the folder for the files that people add to their pages:

```bash
mkdir -p /mnt/user/appdata/inkpact
chown -R 1654:1654 /mnt/user/appdata/inkpact
```

The second line matters. Inkpact does not run as root, but as user 1654. A folder that Unraid makes by itself belongs to root, and Inkpact then stops right away.

## 3. The container

On the Docker tab, choose Add Container, and put this address in the Template field:

```text
https://raw.githubusercontent.com/GotGeeks/Inkpact/main/deploy/unraid/inkpact.xml
```

Fill in:

| Field | What to put there |
| --- | --- |
| Database connection | The address of your Unraid server (not `localhost`) and the password you chose. When both containers are on one custom Docker network, the name of the PostgreSQL container works too |
| Setup code | A code of your own. You type it once, to create the first account |

Mail, single sign-on and other settings are under the advanced settings of the template. You can leave them for later.

## 4. Create your account

Choose Apply, open the web page of the container, and create the administrator's account with your setup code. [First steps](first-steps.md) goes on from there.

## Backups

Inkpact writes a copy of its database into its appdata folder every day. So a daily backup of `/mnt/user/appdata/inkpact` to **another disk or machine** is a complete backup. [Backup and restore](backup.md) says how to put one back.

## Updating

Choose Check for updates on the Docker tab, and then Apply update. The template follows the newest release. [Updating](updating.md) says what happens to your database.

## Your phone and the outside world

Installing Inkpact on a phone and reading offline need HTTPS, so put it behind your reverse proxy. See [HTTPS](https.md).

## With the Docker Compose Manager plugin

If you prefer a stack over the template, add one, and paste [`docker-compose.yml`](../../deploy/docker-compose.yml) and [`.env.example`](../../deploy/.env.example) into it. That one brings its own PostgreSQL. To keep the data in appdata, point the volumes at folders such as `/mnt/user/appdata/inkpact/data`; the one for `/data` has to belong to user 1654.

For a stack that uses the PostgreSQL you have, see [With a PostgreSQL you already run](own-postgresql.md#as-a-stack-on-unraid).
