# With a PostgreSQL you already run

Run Inkpact alone, against a PostgreSQL server you have: on the same machine, a NAS or another host. The image is built from the source, so you can also run changes that are not in a release yet.

> [!TIP]
> On Unraid with the published image, the [template](unraid.md) is simpler. This page is for building it yourself.

## What you need

- **PostgreSQL 18.** Inkpact is tested on that version. An older one and PostgreSQL 19 should work, but the tests do not run on them. Do not use one newer than 19: Inkpact cannot back it up before an update, and then does not start.
- **bash, git, Docker with BuildKit and Docker Compose** on the machine that runs Inkpact.

## 1. Get the source

```bash
git clone https://github.com/GotGeeks/Inkpact.git
cd Inkpact
cp deploy/external-db.env.example deploy/.env
```

## 2. Fill in the settings

Open `deploy/.env`. These matter most:

| Setting | What |
| --- | --- |
| `DB_HOST` | Where PostgreSQL is: the network address of its machine. Not `localhost`, as that is the container itself |
| `DB_PASSWORD` | A long password of letters and digits. A `;` does not work |
| `INKPACT_DATA` | The folder for files and backups, such as `/mnt/user/appdata/inkpact` |
| `PG_CONTAINER` | Optional: the name of your PostgreSQL container. The next step then makes the user and the database in it |
| `INKPACT_NETWORK` | Optional: a Docker network to join. `DB_HOST` can then be the name of the PostgreSQL container |

## 3. Prepare the folder and the database

```bash
deploy/inkpact.sh init
```

This makes the data folder with the right owner. Without `PG_CONTAINER`, make the user and the database yourself:

```sql
CREATE ROLE inkpact LOGIN PASSWORD 'the password from deploy/.env';
CREATE DATABASE inkpact OWNER inkpact;
```

## 4. Build and start

```bash
deploy/inkpact.sh up
deploy/inkpact.sh setup-code
```

The first build takes a few minutes. The second command shows the code for creating the administrator's account. Open `http://<address>:8080` and use it there.

## Everyday commands

| Command | What it does |
| --- | --- |
| `deploy/inkpact.sh update` | Gets the newest source, builds what changed and restarts Inkpact |
| `deploy/inkpact.sh status` | Shows whether Inkpact runs and is ready |
| `deploy/inkpact.sh logs` | Follows the log |
| `deploy/inkpact.sh backup [folder]` | Backs up the database and the files, and checks that both can be read |
| `deploy/inkpact.sh restore <folder>` | Puts such a backup back. It never overwrites a database that has something in it |
| `deploy/inkpact.sh reset-password <email>` | Sets a new password for an account |
| `deploy/inkpact.sh down` | Stops Inkpact. The database and the files stay |

> [!WARNING]
> Backups that this script made before version 0.16 can be broken. `head -c 5 inkpact.dump` has to say `PGDMP`. If it does not, make a new one.

To go back to an earlier version, check out that commit and run `up`. A database that a newer version changed stays changed, so restore its backup from before the update as well.

## As a stack on Unraid

With the Docker Compose Manager plugin you do not need the script:

1. Do steps 1 and 2 of [Inkpact on Unraid](unraid.md): the user, the database and the data folder.
2. On the Docker tab, choose Add New Stack and call it `inkpact`.
3. Paste [`docker-compose.external-db.yml`](../../deploy/docker-compose.external-db.yml) as its compose file, and [`external-db.env.example`](../../deploy/external-db.env.example) as its env file. Fill that in, with `INKPACT_SOURCE` set to `https://github.com/GotGeeks/Inkpact.git#main`.
4. Choose Compose Up. The setup code is in the log of the stack.

To update, choose Compose Up again: it builds the newest source.

To join the network of your PostgreSQL container, add this to the compose file, with the name of that network:

```yaml
networks:
  default:
    name: proxynet
    external: true
```

## When it cannot connect

Check that PostgreSQL accepts connections from the address of the container (`pg_hba.conf`), or put both on one network. If the database belongs to another user than the one Inkpact signs in with, a superuser has to run `CREATE EXTENSION unaccent;` in it once.
